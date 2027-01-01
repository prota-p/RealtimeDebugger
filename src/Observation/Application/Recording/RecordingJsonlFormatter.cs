using RealtimeDebugger.Observation.Domain.Models.Trace;
using System.Text;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Observation.Domain.Services;
using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>The single owner of the schema knowledge of `execution-timeline.jsonl` / `recording-info.json` / the meta of the trace-log extract.</summary>
/// <remarks>
/// execution-timeline is statement-major (1 row = the execution history of 1 statement). It merges `lastTickBefore` (from the Baseline = the last hit before the range starts; 0 = not executed) and
/// `ticks` (the raw list of all hit ticks in the range) into one row, so that both "when did X run?" and "what ran at tick T?" are answered by a single grep.
/// Right after the meta comes the mapping tick → real time (1 row = 1 recorded tick; a sparse sequence in which ticks with no hits have no row), so "when was tick T?" is also a single grep, without interpolation.
/// A statement without a row = never executed (negative evidence is expressed by absence; the same convention as execution-activity.jsonl).
/// </remarks>
internal static class RecordingJsonlFormatter
{
    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.Options;

    /// <summary>Kind of a row of execution-timeline (the `type` field).</summary>
    [Governance.ExternalShape]
    private enum ExecutionTimelineLineType
    {
        /// <summary>First row (what the record belongs to, and the tick range).</summary>
        Meta,

        /// <summary>One recorded tick and its real time.</summary>
        Tick,

        /// <summary>Execution history of one method (an aggregate of the stmt rows).</summary>
        Method,

        /// <summary>Execution history of one statement.</summary>
        Stmt,
    }

    /// <summary>First row of execution-timeline (which run and build, and which range, the execution history is of).</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionTimelineLineType.Meta"/>).</param>
    /// <param name="Project">Key of the project. The field is absent for a project without a key.</param>
    /// <param name="RunId">Run of the record. The identity of the Execution Facts is run × <paramref name="BuildId"/>.</param>
    /// <param name="BuildId">Build of the record. Look up statementId in the Instrumentation Map of this build (the bundled `builds/`).</param>
    /// <param name="ProcessId">Process id of the debuggee. The field is absent for a run where it cannot be read.</param>
    /// <param name="TickRange">Tick range of the record ([first, last], both ends inclusive). The same range as the trace-log extract.</param>
    /// <param name="FrozenAt">Real time of the Freeze.</param>
    [Governance.ExternalShape]
    private sealed record TimelineMetaRecord(
        ExecutionTimelineLineType Type, string? Project, Guid RunId, Guid BuildId, int? ProcessId, IReadOnlyList<ulong> TickRange, DateTimeOffset FrozenAt);

    /// <summary>One recorded tick and its real time. A tick without execution has no row (a sparse sequence).</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionTimelineLineType.Tick"/>).</param>
    /// <param name="Tick">The tick.</param>
    /// <param name="At">Real time of the tick (used to convert the values of `ticks` to real time).</param>
    [Governance.ExternalShape]
    private sealed record TickRecord(ExecutionTimelineLineType Type, ulong Tick, DateTimeOffset At);

    /// <summary>Execution history of one method (an aggregate of the stmt rows). A method executed neither before nor in the range has no row.</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionTimelineLineType.Method"/>).</param>
    /// <param name="File">File of the method (relative path within the project, separated by `/`).</param>
    /// <param name="Method">Method name in the Map.</param>
    /// <param name="LastTickBefore">Last tick executed before the range. 0 means no execution before the range.</param>
    /// <param name="Ticks">Ticks executed in the range (ascending).</param>
    [Governance.ExternalShape]
    private sealed record MethodRecord(ExecutionTimelineLineType Type, string File, string Method, ulong LastTickBefore, IReadOnlyList<ulong> Ticks);

    /// <summary>Execution history of one statement. A statement without a row was executed neither before nor in the range.</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionTimelineLineType.Stmt"/>).</param>
    /// <param name="File">File of the statement (relative path within the project, separated by `/`).</param>
    /// <param name="Line">Start line of the statement.</param>
    /// <param name="Method">Method name of the statement. Empty for a statement that belongs to no method.</param>
    /// <param name="StmtId">Statement number in the Instrumentation Map.</param>
    /// <param name="LastTickBefore">Last tick executed before the range. 0 means no execution before the range.</param>
    /// <param name="Ticks">Ticks executed in the range (ascending).</param>
    [Governance.ExternalShape]
    private sealed record StatementRecord(ExecutionTimelineLineType Type, string File, int Line, string Method, int StmtId, ulong LastTickBefore, IReadOnlyList<ulong> Ticks);

    /// <summary>First row of the trace-log extract of a Recording. The rows themselves have the same shape as the session trace-log.</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Meta"/>).</param>
    /// <param name="Project">Key of the project. The field is absent for a project without a key.</param>
    /// <param name="RunId">Run of the record.</param>
    /// <param name="BuildId">Build of the record.</param>
    /// <param name="ProcessId">Process id of the debuggee. The field is absent for a run where it cannot be read.</param>
    /// <param name="TickRange">Tick range of the record ([first, last], the same as execution-timeline).</param>
    /// <param name="FrozenAt">Real time of the Freeze.</param>
    /// <param name="Gaps">Tick intervals in the range ([first, last]) that Layer 2 discarded because of its own limits (capacity, memory). The absence of hits there means "unknown".</param>
    /// <param name="AtStart">State at the start of the range (so that what continues from before the range is not read as "absent").</param>
    [Governance.ExternalShape]
    private sealed record TraceLogMetaRecord(
        TraceLogLineType Type, string? Project, Guid RunId, Guid BuildId, int? ProcessId, IReadOnlyList<ulong> TickRange, DateTimeOffset FrozenAt,
        IReadOnlyList<ulong[]> Gaps, TraceLogAtStartRecord AtStart);

    /// <summary>State at the start of the record. If there are <c>gaps</c>, all of it is as of the end of those intervals.</summary>
    /// <param name="KnownFromTick">First tick this record knows. 0 means from the start of the run.</param>
    /// <param name="Latest">Latest recorded value per statement last executed before the range (the same shape as a hit row; one per statement).</param>
    /// <param name="Held">Threads held at a WaitPoint since before the range (the same shape as <c>threads</c> of a held row).</param>
    /// <param name="Waited">Last wait per statement before the range.</param>
    /// <param name="CurrentSet">Current set as of the start (rows up to a currentSet row in the range were recorded under this set). The field is absent if unknown.</param>
    [Governance.ExternalShape]
    private sealed record TraceLogAtStartRecord(
        ulong KnownFromTick,
        IReadOnlyList<JsonElement> Latest,
        IReadOnlyList<TraceLogJsonlFormatter.HeldThreadRecord> Held,
        IReadOnlyList<WaitedAtStartRecord> Waited,
        ObservationSetRef? CurrentSet);

    /// <summary>Last wait before the start (<see cref="WaitedStatement"/>).</summary>
    /// <param name="StmtId"><see cref="WaitedStatement.StatementId"/>.</param>
    /// <param name="Tick"><see cref="WaitedStatement.TickSeq"/>.</param>
    /// <param name="Thread"><see cref="WaitedStatement.ThreadId"/>.</param>
    /// <param name="WaitMs"><see cref="WaitedStatement.WaitMs"/>.</param>
    /// <param name="At"><see cref="WaitedStatement.At"/>.</param>
    [Governance.ExternalShape]
    private sealed record WaitedAtStartRecord(int StmtId, ulong Tick, int Thread, int WaitMs, DateTimeOffset At);

    /// <summary>State at the start of the trace-log extract (material for the writing side, and the parse result).</summary>
    internal sealed record TraceLogAtStart(
        ulong KnownFromTick,
        IReadOnlyDictionary<int, RecordedTraceValue> Latest,
        IReadOnlyDictionary<int, HeldStatement> Held,
        IReadOnlyDictionary<int, WaitedStatement> Waited,
        ObservationSetRef? CurrentSet = null);

    /// <summary>`recording-info.json` (the index of the Recording). A folder where this is missing or unreadable is not a usable Recording.</summary>
    /// <param name="FrozenAt">Real time of the Freeze.</param>
    /// <param name="Note">Note attached to the Freeze. The field is absent if there is none.</param>
    /// <param name="Runs">Bundled runs (in order of folder name).</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoRecord(DateTimeOffset FrozenAt, string? Note, IReadOnlyList<RecordingInfoRunRecord> Runs);

    /// <summary>One run in the index. The detailed Run Summary is `run-info.json` in the run folder (a copy from the session).</summary>
    /// <param name="Directory">Name of the run folder.</param>
    /// <param name="RunId"><see cref="Public.ControlApi.RunSummary.RunId"/>.</param>
    /// <param name="ProcessId"><see cref="Public.ControlApi.RunSummary.ProcessId"/>. The field is absent for a run where it cannot be read.</param>
    /// <param name="ProcessName"><see cref="Public.ControlApi.RunSummary.ProcessName"/>.</param>
    /// <param name="StartedAt"><see cref="Public.ControlApi.RunSummary.StartedAt"/>.</param>
    /// <param name="UserLabel"><see cref="Public.ControlApi.RunSummary.UserLabel"/>. The field is absent if there is none.</param>
    /// <param name="Projects">Bundled projects, with their folders and ranges.</param>
    /// <param name="Unrecorded">Marks of observations that could not be put in the record of the run. Always present, even if empty (an index without it is of an old format and cannot be opened).</param>
    /// <param name="NotFrozen">Projects that Freeze left out. Always present, even if empty.</param>
    /// <param name="Screenshots">Amount of bundled screenshots. The field is absent for a run that was not captured.</param>
    /// <param name="TimeRange">Real time of the first and the last tick of the bundled range of the run (two elements). The field is absent for a run with no tick in the range, and in a Recording written before this field existed.</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoRunRecord(
        string Directory,
        Guid RunId,
        int? ProcessId,
        string ProcessName,
        DateTimeOffset StartedAt,
        string? UserLabel,
        IReadOnlyList<RecordingInfoProjectRecord> Projects,
        IReadOnlyList<RecordingInfoUnrecordedRecord> Unrecorded,
        IReadOnlyList<RecordingInfoNotFrozenRecord> NotFrozen,
        RecordingInfoScreenshotsRecord? Screenshots,
        IReadOnlyList<DateTimeOffset>? TimeRange);

    /// <summary>One project that Freeze left out (the same content as <see cref="Public.ControlApi.FreezeNotFrozenProject"/>; the run is the run in the index).</summary>
    /// <param name="BuildId"><see cref="Public.ControlApi.FreezeNotFrozenProject.BuildId"/>.</param>
    /// <param name="Name"><see cref="Public.ControlApi.FreezeNotFrozenProject.Name"/>.</param>
    /// <param name="Reason"><see cref="Public.ControlApi.FreezeNotFrozenProject.Reason"/>.</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoNotFrozenRecord(Guid BuildId, string Name, RecordingNotFrozenReason Reason);

    /// <summary>Mark of an observation that could not be put in the record of the run (the same content as `unrecorded` of run-info).</summary>
    /// <param name="Reason"><see cref="Public.ControlApi.UnrecordedObservationSummary.Reason"/>.</param>
    /// <param name="BuildId"><see cref="Public.ControlApi.UnrecordedObservationSummary.BuildId"/>. The field is absent if unknown.</param>
    /// <param name="Project"><see cref="Public.ControlApi.UnrecordedObservationSummary.ProjectName"/>. The field is absent if unknown.</param>
    /// <param name="FirstTick"><see cref="Public.ControlApi.UnrecordedObservationSummary.FirstTickSeq"/>. The field is absent if unknown.</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoUnrecordedRecord(UnrecordedObservationReason Reason, Guid? BuildId, string? Project, ulong? FirstTick);

    /// <summary>Amount of bundled screenshots. Written if there is a capture interval, even with 0 images.</summary>
    /// <param name="Frames">Number of bundled screenshots.</param>
    /// <param name="Bytes">Total size of the bundled images (in bytes).</param>
    /// <param name="NotCopied">Number of screenshots whose row was copied but whose image could not be read and copied. The field is absent if 0.</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoScreenshotsRecord(int Frames, long Bytes, int? NotCopied);

    /// <summary>One bundled project.</summary>
    /// <param name="Name">Registration name of the project.</param>
    /// <param name="Project">Key of the project. The field is absent for a project without a key.</param>
    /// <param name="BuildId">Build of the record.</param>
    /// <param name="Directory">Path of the folder relative to the run folder. Use this instead of assembling it from the name.</param>
    /// <param name="TickRange">Range of the bundled ticks ([first, last]).</param>
    /// <param name="BuildSnapshot">State of the bundled snapshot. Always written (so that its absence is not read as "complete").</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoProjectRecord(
        string Name, string? Project, Guid BuildId, string Directory, IReadOnlyList<ulong> TickRange, RecordingInfoBuildSnapshotRecord BuildSnapshot);

    /// <summary>State of the bundled snapshot. Which files are missing is in the bundled `build-snapshot.json`.</summary>
    /// <param name="Source"><see cref="BuildSnapshotState.Source"/>. `notAvailable` means that Freeze could not bundle the snapshot (the source and Map of the time cannot be read).</param>
    /// <param name="Reason"><see cref="BuildSnapshotState.Reason"/>. The field is present only when the whole is missing or could not be bundled.</param>
    [Governance.ExternalShape]
    private sealed record RecordingInfoBuildSnapshotRecord(BuildSnapshotSource Source, BuildSnapshotMissingReason? Reason);

    /// <summary>Material of one run row of recording-info. The authority for the detailed metadata is run-info.json directly under the run folder (a duplicate from the session).</summary>
    internal sealed record RecordingInfoRun(
        string Directory,
        Guid RunId,
        int? ProcessId,
        string ProcessName,
        DateTimeOffset StartedAt,
        string? UserLabel,
        IReadOnlyList<RecordingInfoProject> Projects,
        IReadOnlyList<UnrecordedObservation> Unrecorded,
        IReadOnlyList<RecordingNotFrozenProject> NotFrozen,
        RecordingInfoScreenshots? Screenshots = null,
        RecordingInfoTimeRange? TimeRange = null);

    /// <summary>Real time of the first and the last tick of the bundled range of a run (the length a person reads in the Recordings list). The ticks of a run are in order, but the clock can step back, so readers do not assume <paramref name="To"/> is later.</summary>
    internal sealed record RecordingInfoTimeRange(DateTimeOffset From, DateTimeOffset To);

    /// <summary>Amount of `Screenshot`s bundled in the run (a fact; the whole field is omitted if there are none). <paramref name="NotCopied"/> is the number whose row was copied but whose image could not be copied.</summary>
    internal sealed record RecordingInfoScreenshots(int Frames, long Bytes, int NotCopied = 0);

    /// <summary>Range cut out for one project in a run (the tick space is independent per run, so the range has meaning only per run). BuildId is the identity of the Execution Facts and a reference to the bundled builds/; <paramref name="BuildSnapshot"/> and <paramref name="BuildSnapshotReason"/> are the state of the referenced one.</summary>
    /// <param name="Project">Name (Key). null for a project without a key.</param>
    /// <param name="Directory">Path of the folder relative to the run folder (<see cref="SessionFileLayout.TryBuildRunProjectRelativePath"/>).</param>
    internal sealed record RecordingInfoProject(
        string Name, string? Project, Guid BuildId, string Directory, IReadOnlyList<ulong> TickRange, BuildSnapshotSource BuildSnapshot, BuildSnapshotMissingReason? BuildSnapshotReason);

    /// <summary>Assembles the Layer 1 execution history of one project (meta + method aggregates + stmt details). history is immutable, so this can be called on any thread.</summary>
    public static string FormatExecutionTimeline(
        FlightRecorderHistory history,
        ProjectInstrumentationMap map,
        string? projectStableKey,
        Guid runId,
        int? processId,
        DateTimeOffset frozenAt)
    {
        var statementCount = Math.Min(history.StatementCount, map.StatementMappings.Count);

        // Transpose: tick-major sequence of diffs → statement-major lists of hit ticks.
        var ticksByStatement = new List<ulong>?[statementCount];
        var ticksByMethod = new Dictionary<(int FileId, int MethodId), List<ulong>>();
        foreach (var diff in history.Diffs)
        {
            foreach (var statementId in StatementFlagBuffer.EnumerateSetBits(diff.ExecutedBitWords, statementCount))
            {
                (ticksByStatement[statementId] ??= []).Add(diff.TickSeq);

                var mapping = map.StatementMappings[statementId];
                var methodKey = (mapping.FileId, mapping.MethodId);
                if (!ticksByMethod.TryGetValue(methodKey, out var methodTicks))
                {
                    methodTicks = [];
                    ticksByMethod[methodKey] = methodTicks;
                }

                // The diffs are in ascending tick order, so duplicates of the same tick can be removed by comparing only with the last element.
                if (methodTicks.Count == 0 || methodTicks[^1] != diff.TickSeq)
                {
                    methodTicks.Add(diff.TickSeq);
                }
            }
        }

        // lastTickBefore of a method = the maximum Baseline of its statements (ticks are monotonic, so max = latest).
        var baselineByMethod = new Dictionary<(int FileId, int MethodId), ulong>();
        for (var statementId = 0; statementId < statementCount; statementId++)
        {
            var baseline = history.GetBaselineLastHitSeq(statementId);
            if (baseline == 0)
            {
                continue;
            }

            var mapping = map.StatementMappings[statementId];
            var methodKey = (mapping.FileId, mapping.MethodId);
            baselineByMethod[methodKey] = Math.Max(baselineByMethod.GetValueOrDefault(methodKey), baseline);
        }

        var builder = new StringBuilder();
        AppendRecord(builder, new TimelineMetaRecord(
            ExecutionTimelineLineType.Meta, projectStableKey, runId, map.BuildId, processId, [history.BeginTickSeq, history.EndTickSeq], frozenAt));

        // Mapping tick → real time (the definition of the time axis). Each value of the ticks lists that follow can be converted to real time here.
        foreach (var diff in history.Diffs)
        {
            AppendRecord(builder, new TickRecord(ExecutionTimelineLineType.Tick, diff.TickSeq, diff.TickAt));
        }

        // In the order method aggregates → stmt details (overview → details; the same reading order as execution-activity.jsonl).
        for (var fileId = 0; fileId < map.FileMappings.Count; fileId++)
        {
            var file = map.FileMappings[fileId];
            var filePath = NormalizePath(file.FileRelativePath);
            for (var methodId = 0; methodId < file.MethodMappings.Count; methodId++)
            {
                var lastTickBefore = baselineByMethod.GetValueOrDefault((fileId, methodId));
                var ticks = ticksByMethod.GetValueOrDefault((fileId, methodId));
                if (lastTickBefore == 0 && ticks == null)
                {
                    continue;
                }

                AppendRecord(builder, new MethodRecord(
                    ExecutionTimelineLineType.Method, filePath, file.MethodMappings[methodId].MethodName, lastTickBefore, (IReadOnlyList<ulong>?)ticks ?? []));
            }
        }

        var statements = Enumerable.Range(0, statementCount)
            .Select(statementId => (StatementId: statementId, LastTickBefore: history.GetBaselineLastHitSeq(statementId), Ticks: ticksByStatement[statementId]))
            .Where(statement => statement.LastTickBefore != 0 || statement.Ticks != null)
            .Select(statement => (statement.StatementId, statement.LastTickBefore, statement.Ticks, Mapping: map.StatementMappings[statement.StatementId]))
            .OrderBy(statement => statement.Mapping.FileId)
            .ThenBy(statement => statement.Mapping.Span.StartLine)
            .ThenBy(statement => statement.StatementId);

        foreach (var (statementId, lastTickBefore, ticks, mapping) in statements)
        {
            if ((uint)mapping.FileId >= (uint)map.FileMappings.Count)
            {
                continue;
            }

            var file = map.FileMappings[mapping.FileId];
            var methodName = (uint)mapping.MethodId < (uint)file.MethodMappings.Count
                ? file.MethodMappings[mapping.MethodId].MethodName
                : string.Empty;
            AppendRecord(builder, new StatementRecord(
                ExecutionTimelineLineType.Stmt, NormalizePath(file.FileRelativePath), mapping.Span.StartLine, methodName, statementId, lastTickBefore, (IReadOnlyList<ulong>?)ticks ?? []));
        }

        return builder.ToString();
    }

    /// <summary>Assembles the first meta of the trace-log extract. The rows themselves use the session trace-log rows as is (does not add another schema for AI to learn).</summary>
    /// <remarks>
    /// The attribution fields (project / runId / buildId / processId / tickRange) have the same form as the session chunk meta and the execution-timeline meta in the same folder.
    /// Has no time anchor: the extracted rows have their own real time (per hit for hits, per tick for waits), so the only time the meta needs is when it was extracted (frozenAt).
    /// </remarks>
    public static string FormatTraceLogExtractMeta(
        ProjectInstrumentationMap instrumentationMap,
        string? projectStableKey,
        Guid runId,
        int? processId,
        ulong beginTickSeq,
        ulong endTickSeq,
        DateTimeOffset frozenAt,
        IReadOnlyList<(ulong From, ulong To)> gaps,
        TraceLogAtStart atStart)
        => JsonSerializer.Serialize(new TraceLogMetaRecord(
            TraceLogLineType.Meta,
            projectStableKey,
            runId,
            instrumentationMap.BuildId,
            processId,
            [beginTickSeq, endTickSeq],
            frozenAt,
            [.. gaps.Select(gap => new[] { gap.From, gap.To })],
            new TraceLogAtStartRecord(
                atStart.KnownFromTick,
                [.. atStart.Latest.OrderBy(entry => entry.Key).Select(entry => TraceLogJsonlFormatter.ToHitElement(instrumentationMap, entry.Value.TickSeq, entry.Value.Hit))],
                TraceLogJsonlFormatter.ToHeldThreadRecords(atStart.Held),
                [.. atStart.Waited.Values.OrderBy(waited => waited.StatementId).Select(waited => new WaitedAtStartRecord(waited.StatementId, waited.TickSeq, waited.ThreadId, waited.WaitMs, waited.At))],
                atStart.CurrentSet)),
            SerializerOptions) + "\n";

    public static string FormatRecordingInfo(RecordingInfo info)
        => JsonSerializer.Serialize(
            new RecordingInfoRecord(
                info.FrozenAt,
                info.Note,
                [.. info.Runs
                    .Select(run => new RecordingInfoRunRecord(
                        run.Directory,
                        run.RunId,
                        run.ProcessId,
                        run.ProcessName,
                        run.StartedAt,
                        run.UserLabel,
                        [.. run.Projects.Select(project => new RecordingInfoProjectRecord(
                            project.Name, project.Project, project.BuildId, project.Directory, project.TickRange,
                            new RecordingInfoBuildSnapshotRecord(project.BuildSnapshot, project.BuildSnapshotReason)))],
                        [.. run.Unrecorded.Select(unrecorded => new RecordingInfoUnrecordedRecord(
                            unrecorded.Reason, unrecorded.BuildId, unrecorded.ProjectName, unrecorded.FirstTickSeq))],
                        [.. run.NotFrozen.Select(project => new RecordingInfoNotFrozenRecord(project.BuildId, project.ProjectName, project.Reason))],
                        run.Screenshots == null
                            ? null
                            : new RecordingInfoScreenshotsRecord(run.Screenshots.Frames, run.Screenshots.Bytes, run.Screenshots.NotCopied == 0 ? null : run.Screenshots.NotCopied),
                        run.TimeRange is { } timeRange ? [timeRange.From, timeRange.To] : null))
                    .OrderBy(run => run.Directory, StringComparer.Ordinal)]),
            SerializerOptions) + "\n";

    private static void AppendRecord<T>(StringBuilder builder, T record)
        => builder.Append(JsonSerializer.Serialize(record, SerializerOptions)).Append('\n');

    // FileRelativePath of the Instrumentation Map may contain OS-dependent separators. Normalize to `/` to keep grep consistent (the same as the session output).
    private static string NormalizePath(string path) => path.Replace('\\', '/');

    // ---- read codec (the inverse mapping of the same schema knowledge as the write side) ----

    /// <summary>Content of recording-info.json (the index for the Recording list). Both the material for the writing side and the parse result are handled in this form.</summary>
    internal sealed record RecordingInfo(DateTimeOffset FrozenAt, string? Note, IReadOnlyList<RecordingInfoRun> Runs);

    /// <summary>Maps the index to the summary metadata for readers. Both the Freeze response and the list go through here, so the same Recording has the same content.</summary>
    public static RecordingSummary ToSummary(string recordingId, RecordingInfo info)
        => new(
            recordingId,
            info.FrozenAt,
            info.Note,
            [.. info.Runs
                .OrderBy(run => run.Directory, StringComparer.Ordinal)
                .Select(run => new RecordingRunSummary(
                    run.RunId,
                    run.ProcessId,
                    run.ProcessName,
                    run.StartedAt,
                    run.UserLabel,
                    [.. run.Projects.Select(project => new RecordingProjectSummary(
                        project.Name,
                        project.Project,
                        project.BuildId,
                        project.TickRange.Count > 0 ? project.TickRange[0] : 0,
                        project.TickRange.Count > 1 ? project.TickRange[1] : 0,
                        project.BuildSnapshot,
                        project.BuildSnapshotReason))],
                    run.Unrecorded,
                    run.NotFrozen,
                    run.Screenshots?.Frames ?? 0,
                    run.TimeRange is { } timeRange && timeRange.To >= timeRange.From ? timeRange.To - timeRange.From : null))]);

    /// <summary>Reason why recording-info.json cannot be read (the state of the index, before looking at the content).</summary>
    internal enum RecordingInfoProblem
    {
        /// <summary>Broken JSON, a missing required field, or unknown vocabulary.</summary>
        Broken,

        /// <summary>A field that the current writer always writes (unrecorded and notFrozen of a run, the folder and snapshot state of a project) is missing. It is an earlier format, and is not opened because losses would be read as "absent" and the folder is unknown.</summary>
        OldFormat,
    }

    /// <summary>Reads recording-info.json. Broken JSON, a missing required field, and an old format give an unreadable result, and which of them it is is returned in <paramref name="problem"/>.</summary>
    public static ReadResult<RecordingInfo> ParseRecordingInfo(string json, out RecordingInfoProblem problem)
    {
        problem = RecordingInfoProblem.Broken;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!RequiredJsonProperties.HasAll(root, "frozenAt", "runs") || root.GetProperty("runs").ValueKind != JsonValueKind.Array)
            {
                return ShapeMismatch<RecordingInfo>("recording-info.json");
            }

            foreach (var run in root.GetProperty("runs").EnumerateArray())
            {
                // processId is not required: a run whose pid cannot be read (WebAssembly) does not have the field (does not claim 0).
                if (!RequiredJsonProperties.HasAll(run, "directory", "runId", "processName", "startedAt", "projects"))
                {
                    return ShapeMismatch<RecordingInfo>("recording-info.json");
                }

                if (!RequiredJsonProperties.HasAll(run, "unrecorded", "notFrozen")
                    || (run.GetProperty("projects").ValueKind == JsonValueKind.Array
                        && !run.GetProperty("projects").EnumerateArray().All(project => RequiredJsonProperties.HasAll(project, "directory", "buildSnapshot"))))
                {
                    problem = RecordingInfoProblem.OldFormat;
                    return ShapeMismatch<RecordingInfo>("recording-info.json");
                }

                if (run.GetProperty("projects").ValueKind != JsonValueKind.Array
                    || !run.GetProperty("projects").EnumerateArray().All(project =>
                        RequiredJsonProperties.HasAll(project, "name", "buildId", "tickRange") && RequiredJsonProperties.HasAll(project.GetProperty("buildSnapshot"), "source"))
                    || run.GetProperty("unrecorded").ValueKind != JsonValueKind.Array
                    || !run.GetProperty("unrecorded").EnumerateArray().All(unrecorded => RequiredJsonProperties.HasAll(unrecorded, "reason"))
                    || run.GetProperty("notFrozen").ValueKind != JsonValueKind.Array
                    || !run.GetProperty("notFrozen").EnumerateArray().All(project => RequiredJsonProperties.HasAll(project, "buildId", "name", "reason")))
                {
                    return ShapeMismatch<RecordingInfo>("recording-info.json");
                }
            }

            // An unknown string of the vocabulary (snapshot state, reason for not being recorded, reason for being left out) is a JsonException, and is treated as an unreadable index.
            // Skipping it would hide that the source is incomplete, that the record is incomplete, or that a project was left out.
            var record = root.Deserialize<RecordingInfoRecord>(SerializerOptions);
            if (record?.Runs == null || !record.Runs.All(IsComplete))
            {
                return ShapeMismatch<RecordingInfo>("recording-info.json");
            }

            return ReadResult<RecordingInfo>.Read(new RecordingInfo(
                record.FrozenAt,
                record.Note,
                [.. record.Runs.Select(run => new RecordingInfoRun(
                    run.Directory,
                    run.RunId,
                    run.ProcessId,
                    run.ProcessName,
                    run.StartedAt,
                    run.UserLabel,
                    [.. run.Projects.Select(project => new RecordingInfoProject(
                        project.Name, project.Project, project.BuildId, project.Directory, project.TickRange, project.BuildSnapshot.Source, project.BuildSnapshot.Reason))],
                    [.. run.Unrecorded.Select(mark => new UnrecordedObservation(mark.Reason, mark.BuildId, mark.Project, mark.FirstTick))],
                    [.. run.NotFrozen.Select(project => new RecordingNotFrozenProject(project.BuildId, project.Name, project.Reason))],
                    run.Screenshots is { } screenshots ? new RecordingInfoScreenshots(screenshots.Frames, screenshots.Bytes, screenshots.NotCopied ?? 0) : null,
                    // Any other number of elements is not a range (the length is then unknown; the rest of the Recording reads the same).
                    run.TimeRange is [var from, var to] ? new RecordingInfoTimeRange(from, to) : null))]));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return ReadResult<RecordingInfo>.Unreadable(ex.Message);
        }
    }

    // A JSON null goes as is even into elements that do not allow null. Check the required elements here so that the reader does not crash later.
    private static bool IsComplete(RecordingInfoRunRecord? run)
        => run is { Directory: not null, ProcessName: not null, Projects: not null, Unrecorded: not null, NotFrozen: not null }
           && run.Unrecorded.All(mark => mark is not null)
           && run.NotFrozen.All(project => project is { Name: not null })
           && run.Projects.All(project => project is { Name: not null, Directory: not null, TickRange: not null, BuildSnapshot: not null } && project.TickRange.All(TickSeqLimit.IsValid));

    /// <summary>Parse result of execution-timeline.jsonl. method rows (aggregates) can be derived from the stmt details, so they are not read.</summary>
    internal sealed record ExecutionTimelineData(
        Guid RunId,
        Guid BuildId,
        ulong BeginTickSeq,
        ulong EndTickSeq,
        IReadOnlyList<(ulong TickSeq, DateTimeOffset At)> Ticks,
        IReadOnlyList<(int StatementId, ulong LastTickBefore, IReadOnlyList<ulong> Ticks)> Statements);

    /// <summary>Reads execution-timeline.jsonl. A file without a meta row or with a broken row gives an unreadable result.</summary>
    public static ReadResult<ExecutionTimelineData> ParseExecutionTimeline(string jsonl)
    {
        try
        {
            TimelineMetaRecord? meta = null;
            var ticks = new List<(ulong TickSeq, DateTimeOffset At)>();
            var statements = new List<(int StatementId, ulong LastTickBefore, IReadOnlyList<ulong> Ticks)>();
            foreach (var line in EnumerateLines(jsonl))
            {
                using var document = JsonDocument.Parse(line);

                // A row is an object, and type is a known string. A row of a different shape is a broken row (the whole file is treated as unreadable).
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("type", out var type)
                    || !ExternalVocabulary.TryParse<ExecutionTimelineLineType>(type.ValueKind == JsonValueKind.String ? type.GetString() : null, out var lineType))
                {
                    return ShapeMismatch<ExecutionTimelineData>("execution-timeline.jsonl");
                }

                // Treat a row with a missing required field as a broken row, without filling it with the default values of the type (tick 0, the year 0001, statement 0).
                var root = document.RootElement;
                switch (lineType)
                {
                    case ExecutionTimelineLineType.Meta when RequiredJsonProperties.HasAll(root, "runId", "buildId", "tickRange"):
                        meta = root.Deserialize<TimelineMetaRecord>(SerializerOptions);
                        break;
                    case ExecutionTimelineLineType.Tick when RequiredJsonProperties.HasAll(root, "tick", "at"):
                        var tick = root.Deserialize<TickRecord>(SerializerOptions);
                        if (tick != null && !TickSeqLimit.IsValid(tick.Tick))
                        {
                            return ShapeMismatch<ExecutionTimelineData>("execution-timeline.jsonl");
                        }

                        if (tick != null)
                        {
                            ticks.Add((tick.Tick, tick.At));
                        }

                        break;
                    case ExecutionTimelineLineType.Stmt when RequiredJsonProperties.HasAll(root, "stmtId", "lastTickBefore", "ticks"):
                        var statement = root.Deserialize<StatementRecord>(SerializerOptions);
                        if (statement is { Ticks: null } || statement?.Ticks.All(TickSeqLimit.IsValid) == false || statement?.LastTickBefore > TickSeqLimit.Max)
                        {
                            return ShapeMismatch<ExecutionTimelineData>("execution-timeline.jsonl");
                        }

                        if (statement != null)
                        {
                            statements.Add((statement.StmtId, statement.LastTickBefore, statement.Ticks));
                        }

                        break;

                    // A method row is an aggregate that can be derived from the stmt details, so it is not read.
                    case ExecutionTimelineLineType.Method:
                        break;

                    // A row with a missing required field or of an unknown kind is a broken row that the writer does not make (the whole file is unreadable).
                    default:
                        return ShapeMismatch<ExecutionTimelineData>("execution-timeline.jsonl");
                }
            }

            if (meta?.TickRange is not { Count: 2 } || !meta.TickRange.All(TickSeqLimit.IsValid))
            {
                return ShapeMismatch<ExecutionTimelineData>("execution-timeline.jsonl");
            }

            return ReadResult<ExecutionTimelineData>.Read(new ExecutionTimelineData(meta.RunId, meta.BuildId, meta.TickRange[0], meta.TickRange[1], ticks, statements));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return ReadResult<ExecutionTimelineData>.Unreadable(ex.Message);
        }
    }

    /// <summary>Parse result of the meta of the trace-log extract. Gaps = the tick intervals Layer 2 discarded (both ends inclusive).</summary>
    internal sealed record TraceLogExtractData(Guid RunId, Guid BuildId, IReadOnlyList<(ulong From, ulong To)> Gaps, TraceLogAtStart AtStart);

    /// <summary>Reads the first meta row of the trace-log extract. If it is not a meta row, a required field (run, build, the loss intervals) is missing, or the shape of an interval does not match, gives an unreadable result.</summary>
    /// <remarks>Skipping a loss interval would make the range that was lost read as "no loss". If even one does not match the shape, the whole meta is treated as unreadable.</remarks>
    public static ReadResult<TraceLogExtractData> ParseTraceLogExtractMeta(string metaLine)
    {
        try
        {
            using var document = JsonDocument.Parse(metaLine);
            if (!RequiredJsonProperties.HasAll(document.RootElement, "type", "runId", "buildId", "gaps", "atStart")
                || !RequiredJsonProperties.HasAll(document.RootElement.GetProperty("atStart"), "knownFromTick", "latest", "held", "waited"))
            {
                return ShapeMismatch<TraceLogExtractData>("trace-log meta");
            }

            var meta = document.RootElement.Deserialize<TraceLogMetaRecord>(SerializerOptions);
            if (meta == null || meta.Type != TraceLogLineType.Meta || meta.Gaps == null || !meta.Gaps.All(gap => gap is { Length: 2 } && gap.All(TickSeqLimit.IsValid))
                || meta.AtStart is not { Latest: not null, Held: not null, Waited: not null } atStart || !TickSeqLimit.IsValid(atStart.KnownFromTick)
                || !atStart.Held.All(thread => thread is { Node: null or > 0 }) || !atStart.Waited.All(waited => waited is not null && TickSeqLimit.IsValid(waited.Tick)))
            {
                return ShapeMismatch<TraceLogExtractData>("trace-log meta");
            }

            // The latest recorded values have the same shape as hit rows and are read by the same rules (missing fields are not filled with default values). If even one is unreadable, the whole meta is unreadable.
            var latest = new List<TraceLogJsonlFormatter.TraceLogHitLine>(atStart.Latest.Count);
            foreach (var element in atStart.Latest)
            {
                if (!TraceLogJsonlFormatter.ParseHitElement(element).TryGetValue(out var hit) || !TickSeqLimit.IsValid(hit.Tick))
                {
                    return ShapeMismatch<TraceLogExtractData>("trace-log meta");
                }

                latest.Add(hit);
            }

            // If the same statement (the same thread for held) appears twice, the meta is broken (the writer writes one per statement and one per thread).
            if (latest.Select(hit => hit.StmtId).Distinct().Count() != latest.Count
                || atStart.Held.Select(thread => thread.Thread).Distinct().Count() != atStart.Held.Count
                || atStart.Waited.Select(waited => waited.StmtId).Distinct().Count() != atStart.Waited.Count)
            {
                return ShapeMismatch<TraceLogExtractData>("trace-log meta");
            }

            return ReadResult<TraceLogExtractData>.Read(new TraceLogExtractData(
                meta.RunId,
                meta.BuildId,
                [.. meta.Gaps.Select(gap => (gap[0], gap[1]))],
                new TraceLogAtStart(
                    atStart.KnownFromTick,
                    latest.ToDictionary(
                        hit => hit.StmtId,
                        hit => new RecordedTraceValue(hit.Tick, hit.ToHitEntry(meta.BuildId))),
                    TraceLogJsonlFormatter.ToHeld(atStart.Held),
                    atStart.Waited.ToDictionary(waited => waited.StmtId, waited => new WaitedStatement(waited.StmtId, waited.Tick, waited.Thread, waited.WaitMs, waited.At)),
                    atStart.CurrentSet is { SetId.Length: > 0, Name: not null } currentSet ? currentSet : null)));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return ReadResult<TraceLogExtractData>.Unreadable(ex.Message);
        }
    }

    private static ReadResult<T> ShapeMismatch<T>(string what)
        => ReadResult<T>.Unreadable($"The {what} does not have the shape the writer makes (a missing field, an unknown value, or a broken range).");

    /// <summary>Splits JSONL into rows (skips empty lines).</summary>
    public static IEnumerable<string> EnumerateLines(string jsonl)
    {
        foreach (var line in jsonl.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length > 0)
            {
                yield return trimmed;
            }
        }
    }
}
