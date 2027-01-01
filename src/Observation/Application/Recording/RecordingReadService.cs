using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Recording;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Services;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>The reading side of Recordings. Handles the list (the index in recording-info.json), opening (by lease; several at once by id, with a limit), and the three Capture ports for opened Recordings.</summary>
/// <remarks>
/// The reverse path of Freeze: restores both layers with the read codec (the parse side of <see cref="RecordingJsonlFormatter"/> / <see cref="TraceLogJsonlFormatter"/>) and
/// feeds them into ProjectFlightRecorder.Restore, so that the semantics of Capture (boundaries, checkpoints, folding) structurally match those of live.
/// Until one is opened, Observation holds nothing about Recordings, and the same Recording is loaded once no matter how many readers open it (shared by the number of leases, released at 0).
/// The source and Map are looked up in builds/ on the Recording side; if absent, they are "unreadable" (never falls back to the current disk — a self-contained artifact).
/// </remarks>
internal sealed class RecordingReadService(
    ILogger<RecordingReadService> logger,
    DebuggerHostOptions options,
    IRecordingStore recordingStore,
    IScreenshotStore screenshotStore)
{
    // Recordings are handed over between people (untrusted input). RecordingLimits rejects the amount to read, and the amount to allocate from what was read (the same limits as the writer).
    private readonly ILogger<RecordingReadService> _log = logger;

    // Protects: the dictionary of opened Recordings (lookup by id, number of leases) and the consistency of reads. A short lock; never calls out from inside it.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, OpenedEntry> _opened = [];

    // Loading (IO on the order of seconds) is serialized one at a time. Even if two readers open the same id at the same time, one load is enough, and counting toward the limit stays simple.
    private readonly SemaphoreSlim _loading = new(1, 1);

    /// <summary>The number of loaded Recordings changed (loaded or released). Raised on the thread of the side that opens / returns, outside the lock.</summary>
    public event Action<OpenedRecordingUsage>? UsageChanged;

    /// <summary>The number of loaded Recordings and the limit (a state of the whole debugger; the UI shows it as a lamp).</summary>
    public OpenedRecordingUsage Usage
    {
        get
        {
            lock (_gate)
            {
                return new OpenedRecordingUsage(_opened.Count, options.OpenedRecordingLimit);
            }
        }
    }

    // Without an output folder, both the list and opening are disabled (refers to the same single state as Freeze and persistence).
    private string? RecordingsRoot => RtdRootState.Resolve(options).DirectoryPath is { } rtdRoot
        ? RecordingFileLayout.BuildRecordingsDirectory(rtdRoot)
        : null;

    /// <summary>Returns the Recording list from the index in recording-info.json. Those whose index is unreadable (missing, broken, or of an old format) are also included with a reason (never silently removed from the list).</summary>
    /// <remarks>A half-written Recording (recording-info.json, the completion marker, does not exist yet) is also listed as "unreadable". Freeze finishes writing in a few hundred ms, so this disappears at the next reload.</remarks>
    public async Task<RecordingList> GetRecordingsAsync(CancellationToken cancellationToken)
    {
        var recordingsRoot = RecordingsRoot;
        if (recordingsRoot == null)
        {
            return RecordingList.Empty;
        }

        var summaries = new List<RecordingSummary>();
        var unreadable = new List<UnreadableRecording>();
        foreach (var recordingId in recordingStore.EnumerateRecordingDirectoryNames(recordingsRoot).OrderBy(name => name, StringComparer.Ordinal))
        {
            // A broken one is listed as "unreadable" with a reason. The other Recordings appear in the list.
            var (info, problem) = await TryReadRecordingInfoAsync(recordingId, Path.Combine(recordingsRoot, recordingId), cancellationToken).ConfigureAwait(false);
            if (info != null)
            {
                summaries.Add(RecordingJsonlFormatter.ToSummary(recordingId, info));
            }
            else
            {
                unreadable.Add(new UnreadableRecording(recordingId, problem));
            }
        }

        return new RecordingList(summaries, unreadable);
    }

    /// <summary>Opens a Recording and returns a lease. The same id shares the load, and it is released when the last lease is returned. null if it is absent, unreadable, or at the limit on the number (<see cref="Usage"/> shows it as a state).</summary>
    public async Task<OpenedRecordingLease?> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken)
    {
        var recordingsRoot = RecordingsRoot;
        if (recordingsRoot == null || !IsSafeRecordingId(recordingId))
        {
            return null;
        }

        await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var limitReached = false;
            lock (_gate)
            {
                if (_opened.TryGetValue(recordingId, out var shared))
                {
                    shared.Leases++;
                    return new OpenedRecordingLease(shared.Summary, Release);
                }

                limitReached = _opened.Count >= options.OpenedRecordingLimit;
            }

            if (limitReached)
            {
                // The limit is visible in the UI as a lamp (Usage). This does not change the state, so it does not notify either.
                _log.LogInformation("Recording not opened: the limit of opened recordings is reached (limit {Limit}): {RecordingId}", options.OpenedRecordingLimit, recordingId);
                return null;
            }

            var loaded = await LoadAsync(recordingId, Path.Combine(recordingsRoot, recordingId), cancellationToken).ConfigureAwait(false);
            if (loaded == null)
            {
                return null;
            }

            OpenedRecordingUsage usage;
            lock (_gate)
            {
                _opened[recordingId] = loaded;
                usage = new OpenedRecordingUsage(_opened.Count, options.OpenedRecordingLimit);
            }

            UsageChanged?.Invoke(usage);
            return new OpenedRecordingLease(loaded.Summary, Release);
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>Returns a lease. If it is the last lease, releases the loaded Recording.</summary>
    private void Release(string recordingId)
    {
        OpenedRecordingUsage? usage = null;
        lock (_gate)
        {
            if (_opened.TryGetValue(recordingId, out var entry) && --entry.Leases <= 0)
            {
                _opened.Remove(recordingId);
                usage = new OpenedRecordingUsage(_opened.Count, options.OpenedRecordingLimit);
            }
        }

        if (usage is not null)
        {
            _log.LogInformation("Recording released: {RecordingId}", recordingId);
            UsageChanged?.Invoke(usage);
        }
    }

    /// <summary>Restores with the read codec and assembles a read-only history. null if it is absent or unreadable.</summary>
    private async Task<OpenedEntry?> LoadAsync(string recordingId, string recordingDirectory, CancellationToken cancellationToken)
    {
        var (info, problem) = await TryReadRecordingInfoAsync(recordingId, recordingDirectory, cancellationToken).ConfigureAwait(false);
        if (info == null)
        {
            // The list shows it as "unreadable" for the same reason (a lamp). Answer the request to open that it cannot be opened.
            _log.LogWarning("Recording could not be opened: {RecordingId} Reason={Reason}", recordingId, problem);
            return null;
        }

        var projects = new Dictionary<(Guid RunId, Guid BuildId), RestoredProject>();
        var reports = new Dictionary<(Guid RunId, Guid BuildId), ProjectReadReport>();
        foreach (var run in info.Runs)
        {
            foreach (var project in run.Projects)
            {
                var result = await RestoreProjectAsync(recordingId, recordingDirectory, run, project, cancellationToken).ConfigureAwait(false);

                // Hold projects that could not be read too, with a reason (that a project is missing from the Recording is a fact to show, not to drop silently).
                reports[(run.RunId, project.BuildId)] = result.Report;
                if (result.Restored == null)
                {
                    _log.LogWarning(
                        "Recording project could not be read: {RecordingId} RunId={RunId} BuildId={BuildId} Status={Status}",
                        recordingId, run.RunId, project.BuildId, result.Report.Status);
                    continue;
                }

                if (result.Report.UnreadableLines > 0)
                {
                    _log.LogWarning(
                        "Recording project has unreadable lines: {RecordingId} RunId={RunId} BuildId={BuildId} Lines={Lines}",
                        recordingId, run.RunId, project.BuildId, result.Report.UnreadableLines);
                }

                projects[(run.RunId, project.BuildId)] = result.Restored;
            }
        }

        // `Screenshot` is in the run dimension, so read it together, apart from restoring the projects (only the rows; images are read from the files on request).
        var screenshots = new Dictionary<Guid, RunScreenshotIndex>();
        foreach (var run in info.Runs)
        {
            if (ReadScreenshotIndex(recordingId, recordingDirectory, run) is { } index)
            {
                screenshots[run.RunId] = index;
            }
        }

        // Execution Nodes are in the run dimension too. A run without a node file had no nodes (the table is empty). That the file could not be read is held in the report (never silently turned into an empty table).
        var executionNodes = new Dictionary<Guid, ExecutionNodeTable>();
        var runReports = new Dictionary<Guid, OpenedRecordingRun>();
        foreach (var run in info.Runs)
        {
            var (table, status, unreadableLines) = await ReadExecutionNodesAsync(recordingId, recordingDirectory, run, cancellationToken).ConfigureAwait(false);
            executionNodes[run.RunId] = table;
            runReports[run.RunId] = new OpenedRecordingRun(run.RunId, status, unreadableLines);
        }

        _log.LogInformation("Recording opened: {RecordingId} (projects: {ProjectCount})", recordingId, projects.Count);
        return new OpenedEntry(
            new OpenedRecordingState(
                new OpenedRecording(recordingId, info.FrozenAt, info.Note, projects),
                recordingDirectory,
                screenshots,
                executionNodes,
                reports,
                runReports),
            RecordingJsonlFormatter.ToSummary(recordingId, info));
    }

    /// <summary>Table of the Execution Nodes of a run in an opened Recording (follow parents from the node number of a hit). null if it is not open or does not have the run.</summary>
    public ExecutionNodeTable? GetExecutionNodes(string recordingId, Guid runId)
    {
        lock (_gate)
        {
            return _opened.TryGetValue(recordingId, out var entry) ? entry.State.ExecutionNodes.GetValueOrDefault(runId) : null;
        }
    }

    /// <summary>Per-run report of an opened Recording (whether the node file could be read). null if it is not open or the run is not in the index.</summary>
    public OpenedRecordingRun? GetRecordingRun(string recordingId, Guid runId)
    {
        lock (_gate)
        {
            return _opened.TryGetValue(recordingId, out var entry) ? entry.State.RunReports.GetValueOrDefault(runId) : null;
        }
    }

    /// <summary>The loaded Recordings, and what could not be read in them (in order of recording id; runs and projects in the order of the index).</summary>
    public IReadOnlyList<OpenedRecordingReport> ListOpenedReadReports()
    {
        List<OpenedEntry> entries;
        lock (_gate)
        {
            entries = [.. _opened.Values];
        }

        return
        [
            .. entries
                .OrderBy(entry => entry.Summary.RecordingId, StringComparer.Ordinal)
                .Select(entry => new OpenedRecordingReport(
                    entry.Summary.RecordingId,
                    [
                        .. entry.Summary.Runs.Select(run => new OpenedRecordingRunReport(
                            entry.State.RunReports.GetValueOrDefault(run.RunId) ?? new OpenedRecordingRun(run.RunId, RecordingExecutionNodesReadStatus.Broken, 0),
                            [
                                .. run.Projects.Select(project => entry.State.Reports.TryGetValue((run.RunId, project.BuildId), out var report)
                                    ? new OpenedRecordingProjectReport(project.BuildId, project.ProjectName, report.Status, report.MapState, report.UnreadableLines)
                                    : new OpenedRecordingProjectReport(project.BuildId, project.ProjectName, RecordingProjectReadStatus.Broken, RecordingMapState.NotBundled, 0)),
                            ])),
                    ])),
        ];
    }

    /// <summary>
    /// Reads `execution-nodes.jsonl` of the run, and returns the table and a report (whether it could be read, and the number of unreadable rows). An empty table if it is missing or unreadable (hits have node numbers, but their parents cannot be followed).
    /// Unreadable rows, and a file that is not of its own run, are not used (also left in the log).
    /// </summary>
    private async Task<(ExecutionNodeTable Table, RecordingExecutionNodesReadStatus Status, int UnreadableLines)> ReadExecutionNodesAsync(
        string recordingId,
        string recordingDirectory,
        RecordingJsonlFormatter.RecordingInfoRun run,
        CancellationToken cancellationToken)
    {
        // The folder name of the run is a value from recording-info.json (untrusted input).
        if (!SessionFileLayout.IsRunDirectoryName(run.Directory)
            || !ContainedPath.TryCombine(
                recordingDirectory,
                RecordingFileLayout.RunsDirectoryName + "/" + run.Directory + "/" + RecordingFileLayout.ExecutionNodesFileName,
                out var path))
        {
            _log.LogWarning("Recording execution nodes are outside the recording: {RecordingId} RunId={RunId}", recordingId, run.RunId);
            return (new ExecutionNodeTable(), RecordingExecutionNodesReadStatus.PathOutside, 0);
        }

        try
        {
            var file = await recordingStore.ReadFileAsync(path, RecordingLimits.MaxProjectFileBytes, cancellationToken).ConfigureAwait(false);
            if (!file.TryGetValue(out var jsonl))
            {
                if (file.Status == ReadStatus.Missing)
                {
                    return (new ExecutionNodeTable(), RecordingExecutionNodesReadStatus.NotRecorded, 0);
                }

                _log.LogWarning("Recording execution nodes could not be read: {RecordingId} RunId={RunId} Status={Status}", recordingId, run.RunId, file.Status);
                return (
                    new ExecutionNodeTable(),
                    file.Status == ReadStatus.TooLarge ? RecordingExecutionNodesReadStatus.TooLarge : RecordingExecutionNodesReadStatus.Broken,
                    0);
            }

            var nodes = new List<ExecutionNodeEntry>();
            var unreadable = 0;
            var isOwnRun = false;
            foreach (var line in RecordingJsonlFormatter.EnumerateLines(jsonl))
            {
                switch (ExecutionNodeJsonlFormatter.ParseLine(line))
                {
                    case ExecutionNodeJsonlFormatter.NodeFileMetaLine meta:
                        isOwnRun = meta.RunId == run.RunId;
                        break;
                    case ExecutionNodeJsonlFormatter.NodeFileNodeLine node:
                        nodes.Add(node.Node);
                        break;
                    default:
                        unreadable++;
                        break;
                }
            }

            if (!isOwnRun)
            {
                _log.LogWarning("Recording execution nodes are not of this run and are not used: {RecordingId} RunId={RunId}", recordingId, run.RunId);
                return (new ExecutionNodeTable(), RecordingExecutionNodesReadStatus.OtherRun, 0);
            }

            if (unreadable > 0)
            {
                _log.LogWarning("Recording execution nodes have unreadable lines: {RecordingId} RunId={RunId} Lines={Lines}", recordingId, run.RunId, unreadable);
            }

            return (ExecutionNodeTable.Restore(nodes), RecordingExecutionNodesReadStatus.Restored, unreadable);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Recording execution nodes are broken: {RecordingId} RunId={RunId}", recordingId, run.RunId);
            return (new ExecutionNodeTable(), RecordingExecutionNodesReadStatus.Broken, 0);
        }
    }

    /// <summary>Report on whether one loaded Recording could be read.</summary>
    internal sealed record OpenedRecordingReport(string RecordingId, IReadOnlyList<OpenedRecordingRunReport> Runs);

    /// <summary>Report on one run (what is per run, and the projects in the index).</summary>
    internal sealed record OpenedRecordingRunReport(OpenedRecordingRun Run, IReadOnlyList<OpenedRecordingProjectReport> Projects);

    /// <summary>Report on one project (the name in the index, and whether it could be read).</summary>
    internal sealed record OpenedRecordingProjectReport(Guid BuildId, string ProjectName, RecordingProjectReadStatus Status, RecordingMapState MapState, int UnreadableLines);

    /// <summary>A loaded Recording and the number of its leases (released at 0).</summary>
    private sealed class OpenedEntry(OpenedRecordingState state, RecordingSummary summary)
    {
        public OpenedRecordingState State { get; } = state;

        public RecordingSummary Summary { get; } = summary;

        public int Leases { get; set; } = 1;
    }

    public ActivityTickHistory? CaptureActivityTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => FindOpened(recordingId)?.CaptureActivityTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public TraceTickHistory? CaptureTraceTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => FindOpened(recordingId)?.CaptureTraceTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(string recordingId, Guid runId, Guid buildId, ulong tickSeq)
        => FindOpened(recordingId)?.CaptureSnapshot(runId, buildId, tickSeq);

    /// <summary>Read state and coordinate system (the bundled Map and its folder) of a run × project in an opened Recording. null if it is not open or the project is not in the index. A project that could not be read is returned with a reason. Without a Map, the Map and the folder are null (never falls back to the current disk).</summary>
    public OpenedRecordingProject? GetRecordingProject(string recordingId, Guid runId, Guid buildId)
    {
        OpenedRecordingState? opened;
        lock (_gate)
        {
            opened = _opened.TryGetValue(recordingId, out var entry) ? entry.State : null;
        }

        if (opened == null || !opened.Reports.TryGetValue((runId, buildId), out var report))
        {
            return null;
        }

        return new OpenedRecordingProject(
            report.BuildId,
            report.Status,
            report.MapState,
            report.UnreadableLines,
            report.InstrumentationMap,
            report.InstrumentationMap == null ? null : BuildSnapshotDirectoryOf(opened.RecordingDirectory, report.BuildId),
            report.BuildSnapshot);
    }

    private static string BuildSnapshotDirectoryOf(string recordingDirectory, Guid buildId)
        => Path.Combine(recordingDirectory, RecordingFileLayout.BuildsDirectoryName, SessionFileLayout.BuildBuildDirectoryName(buildId));

    private OpenedRecording? FindOpened(string recordingId)
    {
        lock (_gate)
        {
            return _opened.TryGetValue(recordingId, out var entry) ? entry.State.Recording : null;
        }
    }

    /// <summary>Reads `recording-info.json`. If it cannot be read, null and the reason (missing, too large, IO / broken / old format). The failure of one is not spread to the caller (the list).</summary>
    private async Task<(RecordingJsonlFormatter.RecordingInfo? Info, UnreadableRecordingReason Problem)> TryReadRecordingInfoAsync(string recordingId, string recordingDirectory, CancellationToken cancellationToken)
    {
        try
        {
            // A missing index and one that is too large are both reported as "unreadable" (distinct from broken).
            var json = await recordingStore.ReadFileAsync(
                Path.Combine(recordingDirectory, RecordingFileLayout.RecordingInfoFileName), RecordingLimits.MaxRecordingInfoBytes, cancellationToken).ConfigureAwait(false);
            if (!json.TryGetValue(out var content))
            {
                return (null, UnreadableRecordingReason.Unreadable);
            }

            var parsed = RecordingJsonlFormatter.ParseRecordingInfo(content, out var problem);
            return parsed.TryGetValue(out var info)
                ? (info, UnreadableRecordingReason.Broken)
                : (null, problem == RecordingJsonlFormatter.RecordingInfoProblem.OldFormat ? UnreadableRecordingReason.OldFormat : UnreadableRecordingReason.Broken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Recording index could not be read: {RecordingId}", recordingId);
            return (null, UnreadableRecordingReason.Unreadable);
        }
    }

    /// <summary>Restores one project. For broken content (rows of the wrong shape, duplicates of the same tick, numbers out of range), only that project becomes an "unreadable" report.</summary>
    private async Task<RestoreResult> RestoreProjectAsync(
        string recordingId,
        string recordingDirectory,
        RecordingJsonlFormatter.RecordingInfoRun run,
        RecordingJsonlFormatter.RecordingInfoProject project,
        CancellationToken cancellationToken)
    {
        try
        {
            return await TryRestoreProjectAsync(recordingDirectory, run.Directory, project, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var broken = new RestoreResult(null, new ProjectReadReport(project.BuildId, RecordingProjectReadStatus.Broken, RecordingMapState.NotBundled, 0, null, null));
            _log.LogWarning(ex, "Recording project is broken: {RecordingId} RunId={RunId} BuildId={BuildId}", recordingId, run.RunId, project.BuildId);
            return broken;
        }
    }

    /// <summary>Reads the `Screenshot` index of the run. null for a run that was not captured; an "unreadable" index for a broken index (distinct from a run that was not captured).</summary>
    private RunScreenshotIndex? ReadScreenshotIndex(string recordingId, string recordingDirectory, RecordingJsonlFormatter.RecordingInfoRun run)
    {
        try
        {
            return TryReadScreenshotIndex(recordingDirectory, run.Directory);
        }
        catch (Exception ex)
        {
            var unreadable = new RunScreenshotIndex(ScreenshotIndex.Empty, string.Empty, IsIndexUnreadable: true, IsFrozen: true);
            _log.LogWarning(ex, "Recording screenshot index is broken: {RecordingId} RunId={RunId}", recordingId, run.RunId);
            return unreadable;
        }
    }

    /// <summary>Result of reading one project: the restored recorder (null if unreadable), and a report of the read state.</summary>
    private sealed record RestoreResult(RestoredProject? Restored, ProjectReadReport Report);

    /// <param name="BuildSnapshot">State of the bundled snapshot (only when the Map could be read; which files are missing).</param>
    private sealed record ProjectReadReport(
        Guid BuildId,
        RecordingProjectReadStatus Status,
        RecordingMapState MapState,
        int UnreadableLines,
        ProjectInstrumentationMap? InstrumentationMap,
        BuildSnapshotState? BuildSnapshot);

    /// <summary>Parses the JSONL of one project, and assembles the restored recorder and the bundled Map. If unreadable, returns only a report with a reason.</summary>
    private async Task<RestoreResult> TryRestoreProjectAsync(
        string recordingDirectory,
        string runDirectoryName,
        RecordingJsonlFormatter.RecordingInfoProject project,
        CancellationToken cancellationToken)
    {
        // The folder name of the run and the folder of the project are values from recording-info.json (Recordings are handed over between people: untrusted input). Use the folder instead of assembling it from the name.
        if (!SessionFileLayout.TryResolveRunProjectDirectory(recordingDirectory, runDirectoryName, project.Directory, out var projectDirectory))
        {
            return Skipped(RecordingProjectReadStatus.PathOutside);
        }

        var timelineFile = await recordingStore.ReadFileAsync(
            Path.Combine(projectDirectory, RecordingFileLayout.ExecutionTimelineFileName), RecordingLimits.MaxProjectFileBytes, cancellationToken).ConfigureAwait(false);
        var traceLogFile = await recordingStore.ReadFileAsync(
            Path.Combine(projectDirectory, RecordingFileLayout.TraceLogExtractFileName), RecordingLimits.MaxProjectFileBytes, cancellationToken).ConfigureAwait(false);
        if (!timelineFile.TryGetValue(out var timelineJsonl) || !traceLogFile.TryGetValue(out var traceLogJsonl))
        {
            // A file that is too large is not "missing" (it was rejected before reading).
            return Skipped(timelineFile.Status == ReadStatus.TooLarge || traceLogFile.Status == ReadStatus.TooLarge
                ? RecordingProjectReadStatus.TooLarge
                : RecordingProjectReadStatus.FilesMissing);
        }

        if (!RecordingJsonlFormatter.ParseExecutionTimeline(timelineJsonl).TryGetValue(out var timeline))
        {
            return Skipped(RecordingProjectReadStatus.Broken);
        }

        var (map, mapState) = await TryReadBundledMapAsync(recordingDirectory, project.BuildId, cancellationToken).ConfigureAwait(false);
        var buildSnapshot = map == null ? null : await TryReadBundledBuildSnapshotAsync(recordingDirectory, project.BuildId, cancellationToken).ConfigureAwait(false);
        var statementCount = map?.StatementMappings.Count ?? FallbackStatementCount(timeline);

        // Check the amount before allocating. Layer 1 has one sequence of words per tick with hits (the same estimate as the live ring).
        if ((map == null && !RecordingLimits.FitsWithoutBundledMap(statementCount))
            || !RecordingLimits.FitsRestoredActivity((int)statementCount, timeline.Ticks.Count))
        {
            _log.LogWarning(
                "Recording project is too large to restore: BuildId={BuildId} Statements={StatementCount} Ticks={TickCount}",
                project.BuildId, statementCount, timeline.Ticks.Count);
            return Skipped(RecordingProjectReadStatus.TooLarge, mapState);
        }

        var (recorder, unreadableLines) = RestoreRecorder(timeline, traceLogJsonl, project.BuildId, (int)statementCount);
        return new RestoreResult(
            new RestoredProject(project.BuildId, recorder, map),
            new ProjectReadReport(project.BuildId, RecordingProjectReadStatus.Restored, mapState, unreadableLines, map, buildSnapshot));

        RestoreResult Skipped(RecordingProjectReadStatus status, RecordingMapState mapState = RecordingMapState.NotBundled)
            => new(null, new ProjectReadReport(project.BuildId, status, mapState, 0, null, null));
    }

    /// <summary>State of the bundled snapshot (which files are missing). If it is missing or broken, "unknown"; never read as the source being complete.</summary>
    private async Task<BuildSnapshotState> TryReadBundledBuildSnapshotAsync(string recordingDirectory, Guid buildId, CancellationToken cancellationToken)
    {
        var json = await recordingStore.ReadFileAsync(
            Path.Combine(BuildSnapshotDirectoryOf(recordingDirectory, buildId), BuildSnapshotFormatter.FileName),
            InstrumentationMapValidation.MaxFileBytes,
            cancellationToken).ConfigureAwait(false);
        if (json.TryGetValue(out var content) && BuildSnapshotFormatter.Parse(content).TryGetValue(out var state))
        {
            return state;
        }

        _log.LogWarning("Bundled build snapshot state could not be read: BuildId={BuildId}", buildId);
        return BuildSnapshotState.Unknown;
    }

    /// <summary>The bundled Map (the authority for statementCount and the coordinate system) and its state. If it is not bundled or is broken, the Map is null, and reading remains possible within the range of the recorded statements (the state tells the reason).</summary>
    private async Task<(ProjectInstrumentationMap? Map, RecordingMapState State)> TryReadBundledMapAsync(string recordingDirectory, Guid buildId, CancellationToken cancellationToken)
    {
        var mapFile = await recordingStore.ReadFileAsync(
            Path.Combine(BuildSnapshotDirectoryOf(recordingDirectory, buildId), InstrumentationMapFile.Name),
            InstrumentationMapValidation.MaxFileBytes,
            cancellationToken).ConfigureAwait(false);
        if (!mapFile.TryGetValue(out var mapJson))
        {
            // A Map that is bundled but too large is not "not bundled", but a Map that does not pass validation.
            return (null, mapFile.Status == ReadStatus.TooLarge ? RecordingMapState.Broken : RecordingMapState.NotBundled);
        }

        try
        {
            var map = ProjectInstrumentationMapSerializer.Deserialize(mapJson);
            if (map == null)
            {
                return (null, RecordingMapState.Broken);
            }

            // The same validation as registration (ProjectAbsolutePath is a path on the PC that froze it, and is not used for Recordings).
            InstrumentationMapValidation.Validate(map);
            return (map, RecordingMapState.Bundled);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        {
            _log.LogWarning(ex, "Bundled instrumentation map could not be read: BuildId={BuildId}", buildId);
            return (null, RecordingMapState.Broken);
        }
    }

    // Count with long (if the number is at the int limit, + 1 would wrap around to negative). A record with only negative numbers gives 0.
    private static long FallbackStatementCount(RecordingJsonlFormatter.ExecutionTimelineData timeline)
        => timeline.Statements.Count == 0 ? 0 : Math.Max(timeline.Statements.Max(statement => (long)statement.StatementId) + 1, 0);

    /// <summary>Restores both layers. Counts and returns the rows that could not be read (broken rows, numbers out of range, execution without a tick row, ticks of unknown time) (never skips them silently).</summary>
    /// <exception cref="InvalidDataException">The meta or the loss intervals of the trace-log cannot be read (where Layer 2 has losses is unknown, so the whole project is unreadable).</exception>
    private (ProjectFlightRecorder Recorder, int UnreadableLines) RestoreRecorder(
        RecordingJsonlFormatter.ExecutionTimelineData timeline,
        string traceLogJsonl,
        Guid buildId,
        int statementCount)
    {
        var unreadable = 0;

        // Layer 1: transpose the statement-major execution history back to a tick-major sequence of diffs (the inverse mapping of the writer).
        var baseline = new ulong[statementCount];
        var statementsByTick = new Dictionary<ulong, List<int>>();
        foreach (var (statementId, lastTickBefore, ticks) in timeline.Statements)
        {
            if ((uint)statementId >= (uint)statementCount)
            {
                // A row beyond the statement count of the bundled Map (a record inconsistent with the Map).
                unreadable++;
                continue;
            }

            baseline[statementId] = lastTickBefore;
            foreach (var tickSeq in ticks)
            {
                (statementsByTick.TryGetValue(tickSeq, out var list) ? list : statementsByTick[tickSeq] = []).Add(statementId);
            }
        }

        var diffs = new List<ActivityDiff>(timeline.Ticks.Count);
        foreach (var (tickSeq, tickAt) in timeline.Ticks)
        {
            if (!statementsByTick.Remove(tickSeq, out var statementIds))
            {
                continue;
            }

            var words = StatementFlagBuffer.EncodeSetBits(CollectionsMarshal.AsSpan(statementIds), statementCount);
            diffs.Add(new ActivityDiff(tickSeq, tickAt, words));
        }

        // Execution that points to a tick without a tick row (time). The time of the execution is unknown, so count it as one unreadable record per tick.
        unreadable += statementsByTick.Count;

        // Layer 2: regroup the rows per tick. The trace events are in file order = number order.
        var tickAtByTick = timeline.Ticks.ToDictionary(tick => tick.TickSeq, tick => tick.At);
        if (!ParseTraceLogMeta(traceLogJsonl).TryGetValue(out var meta))
        {
            throw new InvalidDataException("The trace-log meta, its gaps, or its starting state cannot be read.");
        }

        var gaps = meta.Gaps;
        var recordsByTick = new SortedDictionary<ulong, TraceTickBucket>();
        foreach (var line in RecordingJsonlFormatter.EnumerateLines(traceLogJsonl))
        {
            switch (TraceLogJsonlFormatter.TryParseLine(line))
            {
                // Count broken rows and rows with a tick of impossible size (the writer does not make them).
                case TraceLogJsonlFormatter.TraceLogBrokenLine:
                case TraceLogJsonlFormatter.TraceLogEventLine { Tick: > TickSeqLimit.Max }:
                case TraceLogJsonlFormatter.TraceLogHeldLine { Tick: > TickSeqLimit.Max }:
                case TraceLogJsonlFormatter.TraceLogCurrentSetLine { Tick: > TickSeqLimit.Max }:
                case TraceLogJsonlFormatter.TraceLogLostLine { ToTick: > TickSeqLimit.Max }:
                case TraceLogJsonlFormatter.TraceLogLostLine { Tick: > TickSeqLimit.Max }:

                // A loss in a Recording always has the tick it belongs to and its real time (Freeze writes them).
                case TraceLogJsonlFormatter.TraceLogLostLine { Tick: null }:
                case TraceLogJsonlFormatter.TraceLogLostLine { At: null }:
                    unreadable++;
                    break;
                case TraceLogJsonlFormatter.TraceLogEventLine traceEvent:
                    // at of a trace event is the real time of the trace event itself, not of the tick (using it in place of the tick's is a last resort).
                    BucketOf(recordsByTick, traceEvent.Tick).Events.Add(traceEvent.ToEntry(buildId));
                    break;
                case TraceLogJsonlFormatter.TraceLogHeldLine held:
                    var heldBucket = BucketOf(recordsByTick, held.Tick);
                    heldBucket.Held = held.Held;
                    heldBucket.TickAt ??= held.At;
                    break;
                case TraceLogJsonlFormatter.TraceLogCurrentSetLine currentSet:
                    var setBucket = BucketOf(recordsByTick, currentSet.Tick);
                    setBucket.CurrentSet = currentSet.CurrentSet;
                    setBucket.TickAt ??= currentSet.At;
                    break;
                case TraceLogJsonlFormatter.TraceLogTickLine tick:
                    // Real time of a tick without execution (Freeze writes it). Takes precedence over the times of other rows.
                    BucketOf(recordsByTick, tick.Tick).TickAt = tick.At;
                    break;
                case TraceLogJsonlFormatter.TraceLogLostLine lost:
                    // The lost rows of a Recording are made from the Flight Recorder, so they are only source and debugger (writer is not carried on ticks).
                    if (TraceLogJsonlFormatter.ToLossEntry(lost, buildId) is { } loss)
                    {
                        var lostBucket = BucketOf(recordsByTick, lost.Tick!.Value);
                        lostBucket.Losses.Add(loss);
                        lostBucket.TickAt ??= lost.At;
                    }
                    else
                    {
                        // A Recording is made from the Flight Recorder, so it contains no writer losses. If it does, the row is one the writer does not make.
                        unreadable++;
                    }

                    break;
            }
        }

        var traceRecords = new List<TraceTickRecord>(recordsByTick.Count);
        foreach (var (tickSeq, bucket) in recordsByTick)
        {
            // The authority for the real time of a tick is the tick row of the timeline. A tick without one (a wait end without execution, a tick with only losses) is filled with the real time its rows have.
            // For a tick where no row has a time, the time is unknown, so count it as unreadable records without letting it claim a default time.
            DateTimeOffset? tickAt = tickAtByTick.TryGetValue(tickSeq, out var at)
                ? at
                : bucket.TickAt ?? (bucket.Events.Count > 0 ? bucket.Events[0].At : null);
            if (tickAt is not { } knownAt)
            {
                unreadable += bucket.Events.Count + bucket.Losses.Count + (bucket.Held == null ? 0 : 1) + (bucket.CurrentSet == null ? 0 : 1);
                continue;
            }

            traceRecords.Add(new TraceTickRecord(tickSeq, knownAt, bucket.Events, bucket.Losses, bucket.Held, bucket.CurrentSet));
        }

        // Restoring the boundaries: the time of the Baseline = the tick of the last evicted diff. Folding at eviction always writes that tick to the Baseline, so
        // max(lastTickBefore) is exactly the internal value of live (not a guess but a unique back-calculation; 0 = no eviction).
        // Layer 2 is complete from right after the gaps if there are any; otherwise it follows Layer 1 (the start of the window when eviction has occurred; the same value as Prune in live).
        // For a record that started midway (nothing evicted), knownFromTick of the meta holds the boundary.
        ulong baselineTickSeq = meta.AtStart.KnownFromTick > 0 ? meta.AtStart.KnownFromTick - 1 : 0;
        foreach (var lastHit in baseline)
        {
            baselineTickSeq = Math.Max(baselineTickSeq, lastHit);
        }

        var traceRetainedFromTickSeq = gaps.Count > 0
            ? gaps.Max(gap => gap.To) + 1
            : baselineTickSeq != 0 ? timeline.BeginTickSeq : 0;

        // Count the latest recorded values at the start that are beyond the statement count of the bundled Map (a record inconsistent with the Map).
        unreadable += meta.AtStart.Latest.Keys.Count(statementId => (uint)statementId >= (uint)statementCount);

#pragma warning disable RTD1504 // There is no value type yet for passing the state at the start of a Recording, so it is passed with the folding part of the Flight Recorder (B412)
        var recorder = ProjectFlightRecorder.Restore(
            statementCount,
            options.FlightRecorderCheckpointIntervalTicks,
            baseline,
            baselineTickSeq,
            Math.Max(traceRetainedFromTickSeq, meta.AtStart.KnownFromTick),
            ProjectTraceState.FromStart(statementCount, meta.AtStart.Latest, meta.AtStart.Held, meta.AtStart.Waited, meta.AtStart.CurrentSet),
            // The time of the state at the start: if there are gaps, Freeze has written it with the discarded records folded up to their end. Otherwise it is the same time as the Baseline of Layer 1.
            gaps.Count > 0 ? Math.Max(gaps.Max(gap => gap.To), baselineTickSeq) : baselineTickSeq,
            diffs,
            traceRecords);
#pragma warning restore RTD1504
        return (recorder, unreadable);
    }

    /// <summary>Reads the first meta of the trace-log (the loss intervals and the state at the start). Gives an unreadable result if the meta is missing or unreadable (never reads "no loss" when the loss intervals are unknown).</summary>
    private static ReadResult<RecordingJsonlFormatter.TraceLogExtractData> ParseTraceLogMeta(string traceLogJsonl)
    {
        foreach (var line in RecordingJsonlFormatter.EnumerateLines(traceLogJsonl))
        {
            return RecordingJsonlFormatter.ParseTraceLogExtractMeta(line);
        }

        return ReadResult<RecordingJsonlFormatter.TraceLogExtractData>.Unreadable("The trace-log has no meta line.");
    }

    private static TraceTickBucket BucketOf(SortedDictionary<ulong, TraceTickBucket> recordsByTick, ulong tickSeq)
    {
        if (!recordsByTick.TryGetValue(tickSeq, out var bucket))
        {
            bucket = new TraceTickBucket();
            recordsByTick[tickSeq] = bucket;
        }

        return bucket;
    }

    // The recording id is the folder name itself. Reject an id that contains path separators or relative references, because it could point outside the recordings root.
    private static bool IsSafeRecordingId(string recordingId)
        => recordingId.Length > 0
           && recordingId != "." && recordingId != ".."
           && recordingId.IndexOfAny(['/', '\\']) < 0
           && recordingId.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    /// <summary>`Screenshot` rows of a run in an opened Recording (null if there are none). The material from which the read port judges as-of.</summary>
    public RunScreenshotIndex? GetScreenshotIndex(string recordingId, Guid runId)
    {
        lock (_gate)
        {
            return _opened.TryGetValue(recordingId, out var entry) ? entry.State.Screenshots.GetValueOrDefault(runId) : null;
        }
    }

    /// <summary>
    /// Deletes one saved Recording (its folder directly under `recordings/`). One that cannot be opened (a broken or old index) can be deleted too.
    /// A loaded one is not deleted (its images are read from the files on request), and neither is the one Freeze is writing.
    /// </summary>
    /// <param name="writingRecordingId">Reads the id Freeze is writing now, at the moment of the check.</param>
    /// <remarks>
    /// The id comes from a page, so it is deleted only when it is the name of a folder the list enumerates (never a path, and never anything outside `recordings/`).
    /// Opening is held off while deleting, so that a Recording is not loaded halfway through its deletion.
    /// </remarks>
    public async Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, Func<string?> writingRecordingId, CancellationToken cancellationToken)
    {
        var recordingsRoot = RecordingsRoot;
        if (recordingsRoot == null || !IsSafeRecordingId(recordingId))
        {
            return RecordingDeleteResult.NotFound;
        }

        await _loading.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_opened.ContainsKey(recordingId))
                {
                    return RecordingDeleteResult.Opened;
                }
            }

            if (!recordingStore.EnumerateRecordingDirectoryNames(recordingsRoot).Contains(recordingId, StringComparer.Ordinal))
            {
                return RecordingDeleteResult.NotFound;
            }

            if (string.Equals(writingRecordingId(), recordingId, StringComparison.Ordinal))
            {
                return RecordingDeleteResult.Writing;
            }

            try
            {
                var deleted = recordingStore.DeleteRecordingDirectory(recordingsRoot, recordingId);
                _log.LogInformation("Recording delete: {RecordingId} Deleted={Deleted}", recordingId, deleted);
                return deleted ? RecordingDeleteResult.Deleted : RecordingDeleteResult.NotFound;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Recording could not be deleted: {RecordingId}", recordingId);
                return RecordingDeleteResult.Failed;
            }
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>
    /// The first and the last `Screenshot` of a Recording, small (for the Recordings list). Read from the files without opening the Recording, so that listing does not load its facts.
    /// null if the Recording is absent or unreadable, carries no image, or its first image cannot be read.
    /// </summary>
    /// <remarks>Of several runs with images, the first in the order of the index is shown, and the others are only counted.</remarks>
    public async Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken)
    {
        var recordingsRoot = RecordingsRoot;
        if (recordingsRoot == null || !IsSafeRecordingId(recordingId))
        {
            return null;
        }

        var recordingDirectory = Path.Combine(recordingsRoot, recordingId);
        var (info, _) = await TryReadRecordingInfoAsync(recordingId, recordingDirectory, cancellationToken).ConfigureAwait(false);
        var captured = info?.Runs
            .Where(run => run.Screenshots is { Frames: > 0 })
            .OrderBy(run => run.Directory, StringComparer.Ordinal)
            .ToList();
        if (captured is not { Count: > 0 } || TryReadScreenshotIndex(recordingDirectory, captured[0].Directory) is not { IsIndexUnreadable: false } index)
        {
            return null;
        }

        var frames = index.Index.Rows.OfType<ScreenshotFrameRow>().ToList();
        if (frames.Count == 0 || ReadThumbnail(index, frames[0]) is not { } first)
        {
            return null;
        }

        var last = frames.Count > 1 ? ReadThumbnail(index, frames[^1]) : null;
        return new RecordingPreview(captured[0].RunId, first, last, captured.Count - 1);
    }

    // The image name in a row is a value inside the Recording, so it is read only when it stays under the folder.
    private ScreenshotThumbnail? ReadThumbnail(RunScreenshotIndex index, ScreenshotFrameRow frame)
        => ContainedPath.TryCombine(index.ScreenshotsDirectory, frame.ThumbnailFileName, out var path)
           && screenshotStore.ReadImage(path).TryGetValue(out var bytes)
            ? new ScreenshotThumbnail(frame.TickSeq, frame.At, frame.Width, frame.Height, bytes)
            : null;

    /// <summary>Reads `screenshots.jsonl` on the Recording side. null if it does not exist (a run that was not captured); an "unreadable" index if it is too large or unreadable.</summary>
    /// <remarks>The folder name of the run and the image names of the frames are values inside the Recording, so only those of the form the writer makes are accepted (frames that do not match are counted as unreadable rows).</remarks>
    private RunScreenshotIndex? TryReadScreenshotIndex(string recordingDirectory, string runDirectoryName)
    {
        if (!SessionFileLayout.IsRunDirectoryName(runDirectoryName)
            || !ContainedPath.TryCombine(recordingDirectory, SessionFileLayout.BuildRunScreenshotsRelativePath(runDirectoryName), out var directory))
        {
            return null;
        }

        var read = screenshotStore.ReadIndexLines(Path.Combine(directory, SessionFileLayout.ScreenshotIndexFileName));
        if (read.Status == ReadStatus.Missing)
        {
            return null;
        }

        if (!read.TryGetValue(out var lines))
        {
            return new RunScreenshotIndex(ScreenshotIndex.Empty, directory, IsIndexUnreadable: true, IsFrozen: true);
        }

        if (lines.Count == 0)
        {
            return null;
        }

        var index = ScreenshotIndexFormatter.ParseIndex(lines);
        var rows = index.Rows
            .Where(row => row is not ScreenshotFrameRow frame
                          || (SessionFileLayout.TryParseScreenshotFileName(frame.FileName, out _)
                              && SessionFileLayout.TryParseScreenshotThumbnailFileName(frame.ThumbnailFileName, out _)))
            .ToList();
        var malformedNames = index.Rows.Count - rows.Count;
        return new RunScreenshotIndex(index with { Rows = rows, UnreadableLines = index.UnreadableLines + malformedNames }, directory, IsFrozen: true);
    }

    private sealed record OpenedRecordingState(
        OpenedRecording Recording,
        string RecordingDirectory,
        IReadOnlyDictionary<Guid, RunScreenshotIndex> Screenshots,
        IReadOnlyDictionary<Guid, ExecutionNodeTable> ExecutionNodes,
        IReadOnlyDictionary<(Guid RunId, Guid BuildId), ProjectReadReport> Reports,
        IReadOnlyDictionary<Guid, OpenedRecordingRun> RunReports);

    private sealed class TraceTickBucket
    {
        public List<TraceEventEntry> Events { get; } = [];

        public IReadOnlyDictionary<int, HeldStatement>? Held { get; set; }

        public ObservationSetRef? CurrentSet { get; set; }

        public List<ObservationLossEntry> Losses { get; } = [];

        public DateTimeOffset? TickAt { get; set; }
    }
}
