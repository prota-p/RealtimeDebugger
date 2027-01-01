using System.Text;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>Executor of Freeze. Captures the Flight Recorder history (both layers) of all live runs, bundles it with run-info, and materializes it to `.rtd/recordings/<recording-id>/runs/<run>/`.</summary>
/// <remarks>
/// A one-off operation that stops neither the recording nor the app. Both layers are copied at the same moment under the same lock, so the tick range does not differ between layers, and the end is not missing either.
/// Bundles all live runs, and decides the range to cut out per run (because the tick space is independent per run; the reader aligns across runs by the real time of the rows).
/// Runs without a record are not bundled.
/// </remarks>
internal sealed class FlightRecorderFreezeService(
    ILogger<FlightRecorderFreezeService> logger,
    DebuggerHostOptions options,
    ProcessRegistrationService processRegistrationService,
    IRecordingStore recordingStore,
    BuildSnapshotStore buildSnapshotStore,
    ScreenshotCaptureWorker screenshotCaptureWorker,
    ScreenshotFreezeCopier screenshotFreezeCopier,
    TimeProvider timeProvider)
{
    private readonly ILogger<FlightRecorderFreezeService> _log = logger;

    // Protects: serial execution of Freeze (no recording-id conflicts or interleaved IO from simultaneous Freezes).
    private readonly SemaphoreSlim _freezeGate = new(1, 1);

    // Id of the Recording being written now (its index does not exist yet). Read so that the list shows "being written" instead of "unreadable". Freeze is the only writer.
    private volatile string? _writingRecordingId;

    /// <summary>Id of the Recording this debugger is writing now (null if it is not writing one).</summary>
    public string? WritingRecordingId => _writingRecordingId;

    /// <summary>Runs Freeze, and returns the folder of the created Recording and a copy of its index (null when disabled).</summary>
    public async Task<FreezeResult?> FreezeAsync(string? note, CancellationToken cancellationToken)
    {
        var rtdRoot = RtdRootState.Resolve(options);
        if (!rtdRoot.IsAvailable)
        {
            _log.LogWarning("Freeze is unavailable because the .rtd root is not set.");
            return null;
        }

        await _freezeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var frozenAt = timeProvider.GetLocalNow();
            var recordingDirectory = await recordingStore.CreateRecordingDirectoryAsync(
                RecordingFileLayout.BuildRecordingsDirectory(rtdRoot.DirectoryPath!),
                RecordingFileLayout.BuildRecordingId(frozenAt),
                cancellationToken).ConfigureAwait(false);
            _writingRecordingId = Path.GetFileName(recordingDirectory);

            // Settle the Capture of all runs before writing (enumerating while writing easily breaks the consistency between the manifest and the actual files).
            var runs = CollectRecordingRuns();

            // Bundle the Build Snapshots (the source at the time + Map) per BuildId, extending the self-containment of the Recording to the source.
            // The state of the snapshots (including that one could not be bundled) is written in the fields of recording-info, so settle it before the index of the runs.
            var buildSnapshots = await CopyBuildSnapshotsAsync(runs, recordingDirectory, cancellationToken).ConfigureAwait(false);

            var runInfos = new List<RecordingJsonlFormatter.RecordingInfoRun>(runs.Count);
            foreach (var run in runs)
            {
                // run-info is a duplicate from the session (brings in the authority of the Run Summary as is, and keeps the Recording self-contained in the run dimension too).
                await recordingStore.WriteFileAsync(
                    Path.Combine(recordingDirectory, RecordingFileLayout.RunsDirectoryName, run.RunDirectoryName, RecordingFileLayout.RunInfoFileName),
                    SessionManifestFormatter.FormatRunInfo(run.Process),
                    cancellationToken).ConfigureAwait(false);

                var projectInfos = new List<RecordingJsonlFormatter.RecordingInfoProject>(run.Projects.Count);
                RecordingJsonlFormatter.RecordingInfoTimeRange? timeRange = null;
                foreach (var (relativeDirectory, project, instrumentationMap, history) in run.Projects)
                {
                    // The folders are separated by identity (run × BuildId) (the same form as the session; projects without a key also go under `_unkeyed`).
                    if (!SessionFileLayout.TryResolveRunProjectDirectory(recordingDirectory, run.RunDirectoryName, relativeDirectory, out var projectDirectory))
                    {
                        // Not reached, because the folder was assembled by this code itself (a second line of defense). Never write outside the Recording. Do not skip silently; leave it in the index as "other".
                        _log.LogWarning(
                            "Project was not frozen because its directory does not resolve inside the recording directory: RunId={RunId}, BuildId={BuildId}",
                            run.Process.RunId, instrumentationMap.BuildId);
                        run.NotFrozen.Add(new RecordingNotFrozenProject(instrumentationMap.BuildId, project.ProjectName, RecordingNotFrozenReason.Other));
                        continue;
                    }

                    var key = project.ProjectStableKey.Length == 0 ? null : project.ProjectStableKey;
                    var timeline = RecordingJsonlFormatter.FormatExecutionTimeline(
                        history, instrumentationMap, key, run.Process.RunId, run.Process.ProcessId, frozenAt);
                    var traceLog = BuildTraceLog(history, instrumentationMap, key, run.Process.RunId, run.Process.ProcessId, frozenAt);

                    // Do not write anything of a size the reader rejects (keeps "what was written can be opened"; the limits and the judgment are RecordingLimits, the same as the reader's).
                    var buildSnapshot = buildSnapshots[instrumentationMap.BuildId];
                    if (!FitsRecordingLimits(history, timeline, traceLog, isMapBundled: buildSnapshot.Source != BuildSnapshotSource.NotAvailable))
                    {
                        _log.LogWarning(
                            "Project was not frozen because its history exceeds the recording limits: RunId={RunId}, BuildId={BuildId}, Statements={StatementCount}, Ticks={TickCount}, TimelineChars={TimelineChars}, TraceLogChars={TraceLogChars}",
                            run.Process.RunId, instrumentationMap.BuildId, history.StatementCount, history.Diffs.Count, timeline.Length, traceLog.Length);
                        run.NotFrozen.Add(new RecordingNotFrozenProject(instrumentationMap.BuildId, project.ProjectName, RecordingNotFrozenReason.TooLarge));
                        continue;
                    }

                    await recordingStore.WriteFileAsync(
                        Path.Combine(projectDirectory, RecordingFileLayout.ExecutionTimelineFileName), timeline, cancellationToken).ConfigureAwait(false);
                    await recordingStore.WriteFileAsync(
                        Path.Combine(projectDirectory, RecordingFileLayout.TraceLogExtractFileName), traceLog, cancellationToken).ConfigureAwait(false);

                    projectInfos.Add(new RecordingJsonlFormatter.RecordingInfoProject(
                        project.ProjectName,
                        key,
                        instrumentationMap.BuildId,
                        relativeDirectory,
                        [history.BeginTickSeq, history.EndTickSeq],
                        buildSnapshot.Source,
                        buildSnapshot.Reason));
                    timeRange = Widen(timeRange, history);
                }

                // Execution Nodes are in the run dimension too (the numbers are one sequence per run, and a parent may be a node of another project).
                await WriteExecutionNodesAsync(run, recordingDirectory, projectInfos, cancellationToken).ConfigureAwait(false);

                // `Screenshot` is in the run dimension, so it is outside the project loop. The range to cut out is the one that covers all projects of the run
                // (because the tick space is independent per run, and the screen belongs to the process).
                var screenshots = projectInfos.Count == 0
                    ? null
                    : screenshotFreezeCopier.Copy(
                        screenshotCaptureWorker.Indexes.GetValueOrDefault(run.Process.RunId),
                        recordingDirectory,
                        run.RunDirectoryName,
                        projectInfos.Min(project => project.TickRange[0]),
                        projectInfos.Max(project => project.TickRange[1]));

                runInfos.Add(new RecordingJsonlFormatter.RecordingInfoRun(
                    run.RunDirectoryName,
                    run.Process.RunId,
                    run.Process.ProcessId,
                    run.Process.ProcessName,
                    run.Process.RunStartedAt,
                    run.Process.UserLabel.Length == 0 ? null : run.Process.UserLabel,
                    projectInfos,
                    run.Process.Unrecorded,
                    run.NotFrozen,
                    screenshots,
                    timeRange));
            }

            // Write recording-info last (its existence = the completion marker that the whole Recording has been written).
            var info = new RecordingJsonlFormatter.RecordingInfo(frozenAt, note, runInfos);
            await recordingStore.WriteFileAsync(
                Path.Combine(recordingDirectory, RecordingFileLayout.RecordingInfoFileName),
                RecordingJsonlFormatter.FormatRecordingInfo(info),
                cancellationToken).ConfigureAwait(false);

            _log.LogInformation("Freeze completed: {RecordingDirectory} (runs: {RunCount})", recordingDirectory, runInfos.Count);

            // The recording id is the folder name itself (the same value used to name it in the list and when opening).
            return new FreezeResult(recordingDirectory, RecordingJsonlFormatter.ToSummary(Path.GetFileName(recordingDirectory), info));
        }
        finally
        {
            _writingRecordingId = null;
            _freezeGate.Release();
        }
    }

    /// <summary>Widens the real-time range of the run by the ticks of one frozen project (the projects of a run share the tick space, but each holds its own ticks).</summary>
    private static RecordingJsonlFormatter.RecordingInfoTimeRange? Widen(RecordingJsonlFormatter.RecordingInfoTimeRange? range, FlightRecorderHistory history)
    {
        foreach (var diff in history.Diffs)
        {
            if (diff.TickSeq < history.BeginTickSeq || diff.TickSeq > history.EndTickSeq)
            {
                continue;
            }

            range = range is null
                ? new RecordingJsonlFormatter.RecordingInfoTimeRange(diff.TickAt, diff.TickAt)
                : new RecordingJsonlFormatter.RecordingInfoTimeRange(
                    diff.TickAt < range.From ? diff.TickAt : range.From,
                    diff.TickAt > range.To ? diff.TickAt : range.To);
        }

        return range;
    }

    /// <summary>
    /// Writes `execution-nodes.jsonl` of the run: the nodes reached by following parents to the end from the hits and waits in the range of the frozen projects and from the held at the start, in number order (parents first). Not written if there is no node at all.
    /// </summary>
    /// <remarks>The table is looked up after the Capture, so nodes discarded in between because of the table limit are not included (the parents of a hit that points to such a node cannot be followed).</remarks>
    private async Task WriteExecutionNodesAsync(
        RecordingRun run,
        string recordingDirectory,
        IReadOnlyList<RecordingJsonlFormatter.RecordingInfoProject> frozenProjects,
        CancellationToken cancellationToken)
    {
        var frozenBuilds = frozenProjects.Select(project => project.BuildId).ToHashSet();
        // Include the held at the start among the starting points too (the wait start of a thread held since before the range is not in the range)
#pragma warning disable RTD1504 // Reads the state at the start of the range (the same reason as TraceStateAtStart below)
        var nodeIds = run.Projects
            .Where(project => frozenBuilds.Contains(project.InstrumentationMap.BuildId))
            .SelectMany(project => project.History.TraceTickRecords
                .Where(record => record.TickSeq >= project.History.BeginTickSeq && record.TickSeq <= project.History.EndTickSeq)
                .SelectMany(record => record.Events.Select(traceEvent => traceEvent.ExecutionNodeId)
                    .Concat(record.Held?.Values.SelectMany(held => held.Threads).Select(thread => thread.ExecutionNodeId) ?? []))
                .Concat(TraceStateAtStart(project.History).Held.Values.SelectMany(held => held.Threads).Select(thread => thread.ExecutionNodeId)));
#pragma warning restore RTD1504
        var nodes = run.Process.ExecutionNodes.CollectWithAncestors(nodeIds);
        if (nodes.Count == 0)
        {
            return;
        }

        var builder = new StringBuilder();
        builder.Append(ExecutionNodeJsonlFormatter.FormatMeta(
            run.Process.RunId,
            run.Process.ProcessId,
            frozenProjects.Min(project => project.TickRange[0]),
            frozenProjects.Max(project => project.TickRange[1]),
            startedAt: null));
        foreach (var node in nodes)
        {
            builder.Append(ExecutionNodeJsonlFormatter.FormatNode(run.Process.GetProject(node.BuildId)?.InstrumentationMap, node));
        }

        var content = builder.ToString();
        if (Encoding.UTF8.GetByteCount(content) > RecordingLimits.MaxProjectFileBytes)
        {
            // Do not write anything of a size the reader rejects. The hits remain; only following parents from the node number becomes impossible.
            _log.LogWarning(
                "Execution nodes were not frozen because the file exceeds the recording limits: RunId={RunId}, Nodes={NodeCount}, Chars={Chars}",
                run.Process.RunId, nodes.Count, content.Length);
            return;
        }

        if (!SessionFileLayout.IsRunDirectoryName(run.RunDirectoryName)
            || !ContainedPath.TryCombine(
                recordingDirectory,
                RecordingFileLayout.RunsDirectoryName + "/" + run.RunDirectoryName + "/" + RecordingFileLayout.ExecutionNodesFileName,
                out var path))
        {
            return;
        }

        await recordingStore.WriteFileAsync(path, content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether the reader can open the record of this project (the same limits and the same judgment as the reader).</summary>
    private static bool FitsRecordingLimits(FlightRecorderHistory history, string timeline, string traceLog, bool isMapBundled)
        => Encoding.UTF8.GetByteCount(timeline) <= RecordingLimits.MaxProjectFileBytes
           && Encoding.UTF8.GetByteCount(traceLog) <= RecordingLimits.MaxProjectFileBytes
           && RecordingLimits.FitsRestoredActivity(history.StatementCount, history.Diffs.Count)
           // For a Recording without a bundled Map, the reader decides the statement count from the numbers in the record (the largest statement number + 1).
           && (isMapBundled || RecordingLimits.FitsWithoutBundledMap(RecordedStatementCount(history)));

    /// <summary>The largest statement number that appears in the record + 1 (statements whose row is written in the execution history = those with a hit in the Baseline or in the window).</summary>
    private static int RecordedStatementCount(FlightRecorderHistory history)
    {
        var count = 0;
        foreach (var diff in history.Diffs)
        {
            count = Math.Max(count, StatementFlagBuffer.HighestSetStatementId(diff.ExecutedBitWords) + 1);
        }

        for (var statementId = history.StatementCount - 1; statementId >= count; statementId--)
        {
            if (history.GetBaselineLastHitSeq(statementId) != 0)
            {
                return statementId + 1;
            }
        }

        return Math.Min(count, history.StatementCount);
    }

    /// <summary>Copies the snapshots of all builds referred to by the bundled runs, one copy per BuildId, and returns the state of the snapshot per build (the caller writes it to recording-info as a fact).</summary>
    /// <remarks>For a build that could be bundled, the state at the time it was taken in (the same as the snapshot state file); for a build that could not be bundled, <see cref="BuildSnapshotMissingReason.NotBundled"/>.</remarks>
    private async Task<Dictionary<Guid, BuildSnapshotState>> CopyBuildSnapshotsAsync(IReadOnlyList<RecordingRun> runs, string recordingDirectory, CancellationToken cancellationToken)
    {
        var states = new Dictionary<Guid, BuildSnapshotState>();
        foreach (var run in runs)
        {
            foreach (var project in run.Projects)
            {
                var buildId = project.InstrumentationMap.BuildId;
                if (states.ContainsKey(buildId))
                {
                    continue;
                }

                var targetDirectory = Path.Combine(
                    recordingDirectory,
                    RecordingFileLayout.BuildsDirectoryName,
                    SessionFileLayout.BuildBuildDirectoryName(buildId));
                if (await buildSnapshotStore.TryCopyBuildToAsync(buildId, targetDirectory, cancellationToken).ConfigureAwait(false))
                {
                    states[buildId] = buildSnapshotStore.TryGetState(buildId) ?? BuildSnapshotState.Unknown;
                }
                else
                {
                    _log.LogWarning("Build snapshot is not available and was not bundled into the recording: BuildId={BuildId}", buildId);
                    states[buildId] = BuildSnapshotState.NotAvailable(BuildSnapshotMissingReason.NotBundled, []);
                }
            }
        }

        return states;
    }

    /// <summary>For all live runs, settles the Capture of the projects that have history. Projects left out are remembered with a reason (listed in the index). A run in which the records of all projects are empty is not bundled (there is truly nothing).</summary>
    private List<RecordingRun> CollectRecordingRuns()
    {
        var runs = new List<RecordingRun>();
        foreach (var process in processRegistrationService.GetProcesses())
        {
            var projects = new List<ProjectCapture>();
            var notFrozen = new List<RecordingNotFrozenProject>();
            foreach (var project in process.Projects.Values)
            {
                // Not reached, because registration validates the Key before creating the project. Kept as a guard that the folder does not point outside (path containment).
                if (!SessionFileLayout.TryBuildRunProjectRelativePath(project.ProjectStableKey, project.BuildId, out var relativeDirectory))
                {
                    _log.LogWarning(
                        "Project was not frozen because its ProjectStableKey points outside the run directory: RunId={RunId}, BuildId={BuildId}",
                        process.RunId, project.BuildId);
                    continue;
                }

                var instrumentationMap = project.InstrumentationMap;

                var history = project.CaptureFlightRecorderHistory();
                if (history.IsEmpty)
                {
                    notFrozen.Add(new RecordingNotFrozenProject(project.BuildId, project.ProjectName, RecordingNotFrozenReason.Empty));
                    continue;
                }

                projects.Add(new ProjectCapture(relativeDirectory, project, instrumentationMap, history));
            }

            if (projects.Count == 0 && notFrozen.All(project => project.Reason == RecordingNotFrozenReason.Empty))
            {
                continue;
            }

            runs.Add(new RecordingRun(
                process,
                SessionFileLayout.BuildRunDirectoryName(process.RunStartedAt, process.RunId),
                projects,
                notFrozen));
        }

        return runs;
    }

    /// <summary>The Layer 2 state at the start of the range: folds the records that remained before the range into the state at the start of the window.</summary>
#pragma warning disable RTD1504 // There is no value type yet for exposing the state at the start, so it is built by borrowing the folding part of the Flight Recorder (B412)
    private static ProjectTraceState TraceStateAtStart(FlightRecorderHistory history)
    {
        var atStart = history.TraceBaseline.Clone();
        foreach (var record in history.TraceTickRecords)
        {
            if (record.TickSeq < history.BeginTickSeq)
            {
                atStart.Apply(record, changes: null);
            }
        }

        return atStart;
    }
#pragma warning restore RTD1504

    /// <summary>Serializes the Capture of Layer 2 (the sequence of Trace Tick Records) in the same row format as the session trace-log. Losses are settled into gaps of the meta from the retention boundary of Layer 2.</summary>
    /// <remarks>
    /// Rows are in the order tick (only for a tick without execution) → currentSet → trace events → held → lost per tick (currentSet to held as in the session writer).
    /// gaps is "the range inside the Layer 1 window that Layer 2 discarded because of its own limits (capacity, memory)" = [Begin, RetainedFrom - 1].
    /// Records before the start of the window are outside the range of the Recording, so they are not written (a temporary remainder until Layer 1 evicts them; they never contain hits).
    /// </remarks>
    private static string BuildTraceLog(
        FlightRecorderHistory history,
        ProjectInstrumentationMap instrumentationMap,
        string? projectStableKey,
        Guid runId,
        int? processId,
        DateTimeOffset frozenAt)
    {
        var beginTickSeq = history.BeginTickSeq;
        var endTickSeq = history.EndTickSeq;

        var gaps = new List<(ulong From, ulong To)>();
        if (history.TraceRetainedFromTickSeq > beginTickSeq)
        {
            gaps.Add((beginTickSeq, Math.Min(history.TraceRetainedFromTickSeq - 1, endTickSeq)));
        }

        // State at the start: fold the records that remained before the range (those not written) into the state at the start of the Layer 2 window (latest recorded values, held, last waits).
        // This keeps the opening side from saying "absent" for the values of statements last executed before the range, and for WaitPoints held since before the range.
        var atStart = TraceStateAtStart(history);

        var knownFromTick = history.BaselineTickSeq == 0 ? 0 : history.BaselineTickSeq + 1;
        var builder = new StringBuilder();
#pragma warning disable RTD1504 // Writes out the state at the start of the range (the same reason as TraceStateAtStart)
        builder.Append(RecordingJsonlFormatter.FormatTraceLogExtractMeta(
            instrumentationMap, projectStableKey, runId, processId, beginTickSeq, endTickSeq, frozenAt, gaps,
            new RecordingJsonlFormatter.TraceLogAtStart(
                knownFromTick,
                atStart.EnumerateLatest().ToDictionary(entry => entry.StatementId, entry => entry.Value),
                atStart.Held,
                atStart.Waited,
                atStart.CurrentSet)));
#pragma warning restore RTD1504

        // The real time of a tick with execution is in the tick row of the timeline. A tick without execution has no row in the timeline, so write a tick row here
        // (the time of a trace event row belongs to the trace event and cannot be used as the time of the tick; without this row the reader would discard the tick as a record of unknown time).
        var executedTicks = history.Diffs.Select(diff => diff.TickSeq).ToHashSet();
        foreach (var record in history.TraceTickRecords)
        {
            if (record.TickSeq < beginTickSeq || record.TickSeq > endTickSeq)
            {
                continue;
            }

            if (!executedTicks.Contains(record.TickSeq))
            {
                builder.Append(TraceLogJsonlFormatter.FormatTick(record.TickSeq, record.TickAt));
            }

            // Write the current set row before the trace events of the tick (the same order as the session writer)
            if (record.CurrentSet is { } currentSet)
            {
                builder.Append(TraceLogJsonlFormatter.FormatCurrentSet(record.TickSeq, record.TickAt, currentSet));
            }

            foreach (var traceEvent in record.Events)
            {
                builder.Append(TraceLogJsonlFormatter.FormatEvent(instrumentationMap, record.TickSeq, traceEvent));
            }

            if (record.Held is { } held)
            {
                builder.Append(TraceLogJsonlFormatter.FormatHeld(record.TickSeq, record.TickAt, held));
            }

            foreach (var loss in record.Losses)
            {
                // Attach the tick it belongs to (the destination when the read codec restores it to a TraceTickRecord; an aid only in Recordings, absent from the continuous output of the session).
                builder.Append(TraceLogJsonlFormatter.FormatLoss(loss, record.TickSeq, record.TickAt));
            }
        }

        return builder.ToString();
    }

    /// <summary>Material of one run to bundle into the Recording (the process that supplies the Run Summary, and the Captures of the projects that have history).</summary>
    private sealed record RecordingRun(
        ObservedProcess Process,
        string RunDirectoryName,
        IReadOnlyList<ProjectCapture> Projects,
        List<RecordingNotFrozenProject> NotFrozen);

    /// <summary>Capture result of one project (the range cut out = the history range in the tick space of the run). The folder is a path relative to the run folder.</summary>
    private readonly record struct ProjectCapture(
        string RelativeDirectory,
        ObservedProject Project,
        ProjectInstrumentationMap InstrumentationMap,
        FlightRecorderHistory History);
}
