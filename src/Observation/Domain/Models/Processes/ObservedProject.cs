using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.ExecutionActivity;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Observed project managed by the debugger. Inside the ObservedProcess aggregate, and exposed outside the boundary as an observable model.</summary>
/// <remarks>
/// BuildId is used to identify the project under a process.
/// The Instrumentation Map itself arrives in the registration message.
/// </remarks>
[DomainRole(DomainRole.Entity)]
public class ObservedProject
{
    public Guid BuildId { get; }

    public string ProjectName { get; }

    /// <summary>Root for reading source on the current disk (only when it is a local absolute path on this PC; otherwise empty, and the disk is not read).</summary>
    public string ProjectRootPath { get; }

    /// <summary>Stable key of the project (the project path relative to the `.rtd/` root). The Instrumentation Map is the authority; an empty string if not baked in (configuration cannot name the project).</summary>
    public string ProjectStableKey => InstrumentationMap.ProjectStableKey ?? string.Empty;

    /// <summary>The Instrumentation Map that arrived at registration. Registration creates only projects whose Map could be read, so it always exists.</summary>
    /// <remarks>
    /// FileMappings / StatementMappings assume sequential numbers, so the view-building side can refer to them directly by array index.
    /// </remarks>
    public ProjectInstrumentationMap InstrumentationMap { get; }

    /// <summary>Drift between the source on the current disk and the build-time hashes, detected at registration (null if not detected or not detectable). The UI shows UI warnings; this only holds the fact.</summary>
    public SourceDriftReport? SourceDrift { get; internal set; }

    /// <summary>State of the Build Snapshot imported at registration (whether the source in the snapshot is complete). Always decided at registration (an import failure is also held as a state).</summary>
    public BuildSnapshotState? BuildSnapshot { get; internal set; }

    /// <summary>Built from the source that arrived at registration (if none arrived, a table that answers only the file and the method name).</summary>
    public StatementAnchorTable StatementAnchors { get; internal set; }

    /// <summary>Index of Statement Starts (sets of statements with the same start position) built from the Map. An Observation Set Row applies to all statements of the Statement Start of the named statement.</summary>
    public StatementStarts StatementStarts { get; }

    private readonly ProjectActivityRecord _ageState;
    private readonly ProjectFlightRecorder _flightRecorder;

    // Construction is confined to Application (ObservedProjectConverter) (not a public ctor, to keep a single creation path for the aggregate).
    internal ObservedProject(
        Guid buildId,
        string projectName,
        string projectRootPath,
        ProjectInstrumentationMap instrumentationMap,
        FlightRecorderRetention flightRecorderRetention)
    {
        ArgumentNullException.ThrowIfNull(instrumentationMap);
        BuildId = buildId;
        ProjectName = projectName ?? string.Empty;
        ProjectRootPath = projectRootPath ?? string.Empty;
        InstrumentationMap = instrumentationMap;
        StatementAnchors = StatementAnchorTable.WithoutSource(instrumentationMap);
        StatementStarts = StatementStarts.Build(instrumentationMap);
        _ageState = new ProjectActivityRecord(instrumentationMap);
        _flightRecorder = new ProjectFlightRecorder(instrumentationMap.StatementMappings.Count, flightRecorderRetention);
    }

    internal void RecordActivityHit(int fileId, int statementId, int methodId, ulong tickSeq)
        => _ageState.RecordHit(fileId, statementId, methodId, tickSeq);

    /// <summary>Records the Activity Diff (hit bit sequence) of this tick in the Flight Recorder ring. Must be called in the same window and by the same writer as the accumulation (RecordActivityHit).</summary>
    internal void RecordActivityDiff(IReadOnlyList<int> executedBitWords, ulong tickSeq, DateTimeOffset timestamp)
        => _flightRecorder.Record(executedBitWords, tickSeq, timestamp);

    /// <summary>Folds the Layer 2 record of this tick (trace events, Observation Loss, the held list) into the derived state and records it in the Flight Recorder ring. Must be called in the same window and by the same writer as RecordActivityDiff.</summary>
    /// <returns>The statements whose Latest Recorded Value changed in this tick, and the values (the difference carried in the tick update).</returns>
    internal IReadOnlyList<LatestTraceValueChange> RecordTraceTick(
        ulong tickSeq,
        DateTimeOffset timestamp,
        IReadOnlyList<TraceEventEntry> events,
        IReadOnlyList<ObservationLossEntry> losses,
        IReadOnlyDictionary<int, HeldStatement>? held,
        ObservationSetRef? currentSet = null)
        => _flightRecorder.RecordTraceTick(tickSeq, timestamp, events, losses, held, currentSet);

    /// <summary>Latest Recorded Value of the statement (current value). null if not hit (including when no Tracepoint is set) or out of range. Remains even after the Tracepoint is removed and outside the ring's window.</summary>
    public RecordedTraceValue? LatestRecordedValueOf(int statementId) => _flightRecorder.CurrentLatestTraceOf(statementId);

    /// <summary>Statements now held at a WaitPoint (current value; both finite and infinite). An immutable dictionary, replaced only when it changes.</summary>
    /// <remarks>When a run ends or reconnects, the whole project is rebuilt, so the lifetime of the aggregate takes care of releasing all held (there is no explicit release operation).</remarks>
    public IReadOnlyDictionary<int, HeldStatement> Held => _flightRecorder.CurrentHeld;

    /// <summary>The current set known to the record of this project (current value). null means it has never been reported yet.</summary>
    public ObservationSetRef? CurrentSet => _flightRecorder.CurrentSet;

    /// <summary>Last wait per statement (trace events of wait ends; current value). An immutable dictionary, replaced only when it changes.</summary>
    public IReadOnlyDictionary<int, WaitedStatement> Waited => _flightRecorder.CurrentWaited;

    /// <summary>Takes a point-in-time copy of the Flight Recorder history (both layers) (the input of Freeze; can be called from any thread).</summary>
    internal FlightRecorderHistory CaptureFlightRecorderHistory() => _flightRecorder.Capture();

    /// <summary>Takes the Layer 2 history of [fromTickSeq, toTickSeq] from the Flight Recorder window (the Read Port for the UI's Trace Log; can be called from any thread).</summary>
    internal TraceTickHistory CaptureTraceTickHistory(ulong fromTickSeq, ulong toTickSeq) => _flightRecorder.CaptureTraceTickHistory(fromTickSeq, toTickSeq);

    /// <summary>Takes the Layer 1 history (Activity Diffs) of [fromTickSeq, toTickSeq] from the Flight Recorder window (the Read Port for the UI's Timeline; can be called from any thread).</summary>
    internal ActivityTickHistory CaptureActivityTickHistory(ulong fromTickSeq, ulong toTickSeq) => _flightRecorder.CaptureActivityTickHistory(fromTickSeq, toTickSeq);

    internal (ActivityTickHistory Activity, TraceTickHistory Trace) CaptureObservationRecords(ulong fromTickSeq, ulong toTickSeq)
        => _flightRecorder.CaptureObservationRecords(fromTickSeq, toTickSeq);

    internal (ulong RetainedFromTickSeq, ulong LatestObservedTickSeq, ObservationSnapshot? Snapshot) CaptureObservationSnapshotWithBoundary(ulong tickSeq)
        => _flightRecorder.CaptureSnapshotWithBoundary(tickSeq);

    /// <summary>Builds the Observation Snapshot of tick T (the accumulation of both layers + the records of T) (the Read Port for seeking; can be called from any thread). null if T is before the window.</summary>
    internal ObservationSnapshot? CaptureSnapshot(ulong tickSeq) => _flightRecorder.CaptureSnapshot(tickSeq);

    internal ProjectFlightRecorder FlightRecorder => _flightRecorder;

    private SessionFileRange? _sessionFiles;

    /// <summary>From where the session's trace-log now remains. null if nothing has been written yet. Can be read from any thread.</summary>
    internal SessionFileRange? SessionFiles => Volatile.Read(ref _sessionFiles);

    /// <summary>Called by the session writer when it opens a file (from the writer's thread).</summary>
    internal void ReportSessionFiles(SessionFileRange range) => Volatile.Write(ref _sessionFiles, range);

    internal IEnumerable<(int FileId, ulong LastHitSeq)> EnumerateFileActivity() => _ageState.EnumerateFiles();

    internal IEnumerable<(int StatementId, ulong LastHitSeq)> EnumerateStatementActivity(int fileId) => _ageState.EnumerateStatements(fileId);

    /// <summary>processId is part of the Run Summary (for the meta of session files). The project does not use it for identification, so it does not hold it, and the caller passes it from the run.</summary>
    internal ExecutionActivitySnapshot CaptureActivitySnapshot(int? processId, ulong tickSeq, DateTimeOffset timestamp)
        => new(InstrumentationMap, processId, tickSeq, timestamp, _ageState.Clone());
}
