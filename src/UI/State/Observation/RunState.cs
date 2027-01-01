using System.Collections.Concurrent;
using System.Threading;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Run Summary (facts used for identification on the display). Carried only by registration, so it is gathered into one immutable value.
/// </summary>
/// <remarks>
/// If it could be rewritten field by field, the renderer thread could read while the observation thread is writing, and
/// the set would be torn, such as "new name + old start time" (<see cref="StartedAt"/> is 16 bytes, so
/// even alone a torn read is possible). Replacing a reference is atomic, so it is swapped whole, which
/// puts the cross-thread premise in the type.
/// </remarks>
internal sealed record RunSummary(
    int? ProcessId,
    string ProcessName,
    string MachineName,
    string EntryAssemblyName,
    string UserLabel,
    DateTimeOffset StartedAt)
{
    /// <summary>Provisional value for when a tick arrives before registration. Replaced with facts as soon as registration arrives.</summary>
    public static RunSummary Provisional(int? processId, DateTimeOffset startedAt) =>
        new(processId, string.Empty, string.Empty, string.Empty, string.Empty, startedAt);
}

/// <summary>
/// The last processed tick for the run, and its real time.
/// </summary>
/// <remarks>
/// If the tick number and the time were written separately, the renderer thread could read the set "new number + old time"
/// (the time is 16 bytes, so even alone a torn read is possible). Replacing a reference is atomic, so they are gathered into one.
/// </remarks>
internal sealed record RunTick(ulong Seq, DateTimeOffset At)
{
    public static readonly RunTick None = new(0, default);
}

/// <summary>
/// Facts the Observation State Store holds per run (one launch of a debuggee process).
/// Holds no aggregation or threshold decisions for display (that is the job of the Projection).
/// </summary>
/// <remarks>Updates come from the observation thread and reads from the renderer thread. Mutable state is kept as replacement of immutable values, or as arrays whose element writes are atomic.</remarks>
internal sealed class RunState(Guid runId, RunSummary summary)
{
    private static readonly IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> NoScreenshotCoverage =
        new Dictionary<ScreenshotCoverageKey, ScreenshotCoverage>();

    private readonly ConcurrentDictionary<Guid, RunProjectState> _projects = new();
    private RunSummary _summary = summary;
    private RunTick _tick = RunTick.None;
    private IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> _screenshotCoverage = NoScreenshotCoverage;
    private bool _isRunning = true;
    private IReadOnlyList<UnrecordedObservation> _unrecorded = [];
    private RunEnd? _end;

    // The original live run; only a run of a snapshot pinned in LIVE has it. The current state of the run (Run Summary, alive or not, marks, capture state) has no position in time, so
    // it is read from the original without copying. What it holds itself is only the tick and the facts of its projects.
    private RunState? _origin;

    private RunState Current => _origin ?? this;

    /// <summary>
    /// Creates the run of a snapshot pinned in LIVE (held by the Viewpoint part; observation-store.md「Recording の読み取り」). The caller adds its projects with
    /// <see cref="RunProjectState.PinnedViewOf"/> and replaces the facts with the snapshot of tick T.
    /// </summary>
    public static RunState PinnedViewOf(RunState origin) => new(origin.RunId, origin.Summary) { _origin = origin };

    public Guid RunId { get; } = runId;

    public int? ProcessId => Summary.ProcessId;

    public string ProcessName => Summary.ProcessName;

    public string MachineName => Summary.MachineName;

    public string EntryAssemblyName => Summary.EntryAssemblyName;

    /// <summary>Label given by the user (empty if none). Part of the Run Summary, used to interpret the grouping of runs.</summary>
    public string UserLabel => Summary.UserLabel;

    public DateTimeOffset StartedAt => Summary.StartedAt;

    /// <summary>Ended runs are not removed from the display either (ending is a fact, not a reason to delete the results of observation).</summary>
    public bool IsRunning => Volatile.Read(ref Current._isRunning);

    /// <summary>The last processed tick for this run. The basis of age (= current tick − last hit tick).</summary>
    /// <remarks>
    /// There is one tick per run (process). The debuggee puts the activity of all projects in every flush, so the ticks of its projects
    /// never advance separately, and none is held per project. The Projection reads the tick **first and only once**, and then reads the last hits
    /// (in the reverse order, hits of this tick would briefly appear one step cooler).
    /// </remarks>
    public ulong TickSeq => Tick.Seq;

    /// <summary>Real time of the tick (alignment across runs and machines uses this time, not the tick number).</summary>
    public DateTimeOffset LastTickAt => Tick.At;

    public IReadOnlyCollection<RunProjectState> Projects => _projects.Values.ToList();

    /// <summary>Copy of the `Screenshot Coverage` of this run (looked up by project × entry). Replacement of an immutable dictionary like `Held`, so readers take no lock.</summary>
    /// <remarks>
    /// Held per run, not per project. The judgment of `Screenshot` follows the process, not the Build (the debugger itself carries it out), so
    /// the key differs from <see cref="RunProjectState"/> (looked up by BuildId) (configuration-persistence.md「観測設定の適用モデル」).
    /// </remarks>
    public IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> ScreenshotCoverage => Volatile.Read(ref Current._screenshotCoverage);

    /// <summary>Copies one capture state (if <paramref name="coverage"/> is null, the target disappeared).</summary>
    /// <returns>Whether the state changed.</returns>
    public bool ApplyScreenshotCoverage(ScreenshotCoverageKey key, ScreenshotCoverage? coverage)
    {
        var current = ScreenshotCoverage;
        if (coverage == null ? !current.ContainsKey(key) : current.TryGetValue(key, out var existing) && existing == coverage)
        {
            return false;
        }

        var next = new Dictionary<ScreenshotCoverageKey, ScreenshotCoverage>(current);
        if (coverage == null)
        {
            next.Remove(key);
        }
        else
        {
            next[key] = coverage;
        }

        Volatile.Write(ref _screenshotCoverage, next);
        return true;
    }

    /// <summary>Run name on the display. The label first; if absent, the entry assembly name; if that is absent too, the process name.</summary>
    public string DisplayName
    {
        get
        {
            var summary = Summary;

            return !string.IsNullOrEmpty(summary.UserLabel) ? summary.UserLabel
                : !string.IsNullOrEmpty(summary.EntryAssemblyName) ? summary.EntryAssemblyName
                : summary.ProcessName;
        }
    }

    private RunSummary Summary => Volatile.Read(ref Current._summary);

    private RunTick Tick => Volatile.Read(ref _tick);

    /// <summary>Takes in the Run Summary that arrived by registration. Registration is the only source of the Run Summary, so it is replaced whole.</summary>
    public void ApplySummary(RunSummary summary) => Volatile.Write(ref _summary, summary);

    /// <summary>Ended. Holds how it ended (with a signal, or disconnected without one). The usage is removed without keeping the last value.</summary>
    public void MarkTerminated(RunEnd? end = null)
    {
        Volatile.Write(ref _end, end);
        Volatile.Write(ref _isRunning, false);
        ApplyUsage(null, readAt: null);
    }

    /// <summary>
    /// `Observation Usage` of this run (the current value; a copy from the read port of Observation). Only live runs have it; null for ended runs and runs of a Recording.
    /// The run of a pinned snapshot also reads the current value of the original (it does not follow the position in time).
    /// </summary>
    public ObservationUsageSummary? Usage => Volatile.Read(ref Current._usage);

    /// <summary>Time of the tick at which the usage was last read. Only the observation thread reads and writes it (to decide the reading interval).</summary>
    public DateTimeOffset? UsageReadAt { get; private set; }

    /// <summary>Copies the usage read (observation thread).</summary>
    public void ApplyUsage(ObservationUsageSummary? usage, DateTimeOffset? readAt)
    {
        UsageReadAt = readAt;
        Volatile.Write(ref _usage, usage);
    }

    private ObservationUsageSummary? _usage;

    /// <summary>End of the run (the current state; disappears if the same run reconnects). null for running runs and runs of a Recording.</summary>
    public RunEnd? End => Volatile.Read(ref Current._end);

    /// <summary>
    /// The record of this run is not complete (there are marks of observations that could not be put in the record, or it was disconnected without a signal and what follows the last tick is unknown).
    /// Shown in the first row of Trace Log and in "runs whose record is not complete" in the status bar.
    /// </summary>
    public bool IsRecordIncomplete => IsIncomplete(Unrecorded, End);

    /// <summary>
    /// Decides from the marks and the end whether the record is not complete (the run and the Projection of its Trace Log use the same decision).
    /// Marks of what could not be written to the session files (<see cref="UnrecordedObservationReason.NotWrittenToSession"/>) are not counted: the record on the screen is complete, and
    /// only the files the AI reads are missing something (they are shown in the first row of Trace Log).
    /// </summary>
    public static bool IsIncomplete(IReadOnlyList<UnrecordedObservation> unrecorded, RunEnd? end)
        => unrecorded.Any(mark => mark.Reason != UnrecordedObservationReason.NotWrittenToSession) || end is { Kind: RunEndKind.Disconnected };

    /// <summary>
    /// Marks of observations that could not be put in the record of this run (scope of the whole run; facts that do not disappear, drawn in the sequence of facts). A reference to an immutable sequence of Observation.
    /// If not empty, "absent" in this run cannot be fully trusted (shown in the first row of Trace Log and in `loss` of the status bar).
    /// </summary>
    public IReadOnlyList<UnrecordedObservation> Unrecorded => Volatile.Read(ref Current._unrecorded);

    /// <summary>Copies the list of marks of the run that arrived with a tick (an immutable sequence, so only the reference is replaced).</summary>
    public void ApplyUnrecorded(IReadOnlyList<UnrecordedObservation> unrecorded) => Volatile.Write(ref _unrecorded, unrecorded);

    /// <summary>
    /// Whether anything is missing in the record of this run (the mark on the run row in Explorer). Either the record is not complete (<see cref="IsRecordIncomplete"/>), or
    /// something could not be read in the Opened Recording. Details are in the first row of Trace Log.
    /// </summary>
    public bool HasRecordGap => IsRecordIncomplete || RecordingReadIssues.Count > 0 || RecordingNodeReadIssue is not null;

    /// <summary>
    /// How far the copy on the screen is behind the Flight Recorder (a lamp; returns to <see cref="RunDisplayLag.None"/> once it catches up).
    /// If taking in a tick fails, <see cref="RunDisplayLag.Behind"/> (taken again from a snapshot at the next tick); if taking it again also keeps failing,
    /// <see cref="RunDisplayLag.NotCatchingUp"/>. While it is not None, the heat and latest values of this run may be old. The original is intact.
    /// </summary>
    public RunDisplayLag DisplayLag => Volatile.Read(ref Current._displayLagAttempts) switch
    {
        0 => RunDisplayLag.None,
        1 => RunDisplayLag.Behind,
        _ => RunDisplayLag.NotCatchingUp,
    };

    /// <summary>Counts once that the copy on the screen could not catch up (failure to take in or take again) (observation thread).</summary>
    [Governance.MarkSink]
    public void ReportDisplayBehind() => Volatile.Write(ref _displayLagAttempts, Math.Min(_displayLagAttempts + 1, 2));

    /// <summary>The copy on the screen caught up (observation thread).</summary>
    public void MarkDisplayCaughtUp() => Volatile.Write(ref _displayLagAttempts, 0);

    // Number of times it could not catch up (stops at 2; 0 = caught up). Only the observation thread writes it.
    private int _displayLagAttempts;

    /// <summary>
    /// What could not be read per project (projects not read, corrupted lines, no Map); only runs of a Recording have it. Facts about the contents of the Recording, which do not change while it is open.
    /// Empty for live runs. Shown in the reason of the "unreadable" mark in Explorer and in the first row of Trace Log.
    /// </summary>
    public IReadOnlyList<RecordingProjectReadIssue> RecordingReadIssues { get; private set; } = [];

    /// <summary>Copies what could not be read when the Recording was opened (only once, when opened).</summary>
    public void ApplyRecordingReadIssues(IReadOnlyList<RecordingProjectReadIssue> issues) => RecordingReadIssues = issues;

    /// <summary>That the record of Execution Nodes of this run could not be read in the Opened Recording. null if it was read (also for live).</summary>
    public RecordingNodeReadIssue? RecordingNodeReadIssue { get; private set; }

    /// <summary>Copies that the nodes could not be read when the Recording was opened (only once, when opened).</summary>
    public void ApplyRecordingNodeReadIssue(RecordingNodeReadIssue issue) => RecordingNodeReadIssue = issue;

    /// <summary>Returns to the fact that the run is alive. A reconnection after a brief disconnection is notified again with the same RunId, so ended → restored can happen.</summary>
    public void MarkRunning()
    {
        Volatile.Write(ref _end, null);
        Volatile.Write(ref _isRunning, true);
    }

    /// <summary>Records that processing of this tick has finished.</summary>
    /// <remarks>
    /// Call this after recording all hits of its projects. In this order, a reader that cuts in briefly sees
    /// the set "last hit tick &gt; current tick". <c>HeatIntensity.FromAge</c> clamps this to the maximum
    /// intensity, so the display does not break (the latest hit appears hottest, which is also correct in meaning).
    /// In the reverse order, hits of this tick would briefly appear one step cooler.
    /// </remarks>
    public void AdvanceTick(ulong tickSeq, DateTimeOffset timestamp) =>
        Volatile.Write(ref _tick, new RunTick(tickSeq, timestamp));

    public RunProjectState GetOrAddProject(Guid buildId, Func<RunProjectState> factory) =>
        _projects.GetOrAdd(buildId, _ => factory());

    /// <summary>Releases all Held of its projects (following the end or reconnection of the run = the fail-open release on the debuggee side).</summary>
    public void ClearHeld()
    {
        foreach (var project in _projects.Values)
        {
            project.ClearHeld();
        }
    }

    public RunProjectState? FindProject(Guid buildId) =>
        _projects.TryGetValue(buildId, out var project) ? project : null;
}

/// <summary>Whether the copy of the run on the screen has caught up with the Flight Recorder (<see cref="RunState.DisplayLag"/>).</summary>
public enum RunDisplayLag
{
    None,

    /// <summary>Taking in a tick failed. Taken again from a snapshot at the next tick.</summary>
    Behind,

    /// <summary>Taking it again also keeps failing.</summary>
    NotCatchingUp,
}

/// <summary>Where the source of a project is (facts that arrive by registration). Drift per file is copied into an array by fileIndex.</summary>
internal sealed record ProjectSource(string RootPath, string? BuildSnapshotDirectory, SourceDrift[] DriftByFile, bool[] NotInSnapshotByFile, bool IsSnapshotStateUnknown);

internal enum ProjectDisplayGap
{
    /// <summary>The tick sought to is outside the recorded range of this project (values are cleared).</summary>
    OutsideRecordedRange,

    /// <summary>The lengths of the snapshot and the Map differ (an inconsistency in RTD itself; the part that does not match appears as not executed).</summary>
    InternalInconsistency,
}

/// <summary>For one project of a run, holds what was hit and when.</summary>
/// <remarks>
/// <para>
/// Last hit ticks are held in a dense array of the size of the Map (index = statementId; 0 is not executed), allocated only once, at registration.
/// </para>
/// <para>
/// There is a single writer per family (the tick processing loop for live, seek <see cref="ApplySnapshot"/> for the Opened Recording), and the reader is the renderer. The basis for having no lock is the single writer.
/// What is not guaranteed is the consistency of sets of multiple elements; the gap is at most 1 tick and only in the direction "the tick is old and the hit is new" (<see cref="RunState.AdvanceTick"/>).
/// </para>
/// <para>
/// The derived state of Layer 2 is a copy of the current values of Observation (observation-store.md「観測事実の保持と取り出し」). The elements are references to immutable records, so the set for one statement is always consistent.
/// </para>
/// </remarks>
internal sealed class RunProjectState
{
    private static readonly IReadOnlyDictionary<int, HeldStatement> NoHeld = new Dictionary<int, HeldStatement>();
    private static readonly IReadOnlyDictionary<int, WaitedStatement> NoWaited = new Dictionary<int, WaitedStatement>();

    private readonly ulong[] _lastHitByStatement;
    private readonly RecordedTraceValue?[] _latestRecordedValueByStatement;

    private ProjectSource _source;
    private IReadOnlyDictionary<int, HeldStatement> _held = NoHeld;
    private IReadOnlyDictionary<int, WaitedStatement> _waited = NoWaited;
    private ProjectObservationConfigurationStatus _observationConfigurationStatus = ProjectObservationConfigurationStatus.None;
    private long _lossCount;

    public RunProjectState(Guid buildId, string projectName, ProjectInstrumentationMap instrumentationMap, ProjectSourceSnapshot source)
    {
        BuildId = buildId;
        ProjectName = projectName;
        InstrumentationMap = instrumentationMap;
        Index = InstrumentationMapIndex.Build(instrumentationMap);
        StatementStarts = StatementStarts.Build(instrumentationMap);
        _lastHitByStatement = new ulong[instrumentationMap.StatementMappings.Count];
        _latestRecordedValueByStatement = new RecordedTraceValue?[instrumentationMap.StatementMappings.Count];
        _source = ToProjectSource(source);
    }

    private RunProjectState(RunProjectState origin)
    {
        BuildId = origin.BuildId;
        ProjectName = origin.ProjectName;
        InstrumentationMap = origin.InstrumentationMap;
        Index = origin.Index;
        StatementStarts = origin.StatementStarts;
        _lastHitByStatement = new ulong[origin._lastHitByStatement.Length];
        _latestRecordedValueByStatement = new RecordedTraceValue?[origin._lastHitByStatement.Length];
        _source = origin.Source;
        _origin = origin;
    }

    // The original live project; only a project of a snapshot pinned in LIVE has it. The current state that has no position in time (where the source is, the judgments on intent, the number discarded) is
    // read from the original without copying. What it holds itself is only the facts of tick T (accumulation of both layers, Held, Waited Statements).
    private readonly RunProjectState? _origin;

    private RunProjectState Current => _origin ?? this;

    /// <summary>
    /// Creates the project of a snapshot pinned in LIVE. The Map and indexes point to the same ones as the original, and the facts are empty (the caller places the snapshot of tick T with <see cref="ApplySnapshot"/>).
    /// </summary>
    public static RunProjectState PinnedViewOf(RunProjectState origin) => new(origin);

    public Guid BuildId { get; }

    public string ProjectName { get; }

    public ProjectInstrumentationMap InstrumentationMap { get; }

    /// <summary>Immutable index derived from the Map (file / method / line → statement). Projections use it to narrow the range they scan.</summary>
    public InstrumentationMapIndex Index { get; }

    /// <summary>Index of starts (groups of statements that begin at the same position). Painting, stepping through, labels, and the Values pane read from here.</summary>
    public StatementStarts StatementStarts { get; }

    /// <summary>Project root on the current disk (empty if registration has not arrived).</summary>
    public string ProjectRootPath => Source.RootPath;

    /// <summary>Storage location of the Build Snapshot already taken in. null if there is none.</summary>
    public string? BuildSnapshotDirectory => Source.BuildSnapshotDirectory;

    /// <summary>The state of the snapshot cannot be read (for which files the source of that time is missing is unknown).</summary>
    public bool IsSnapshotStateUnknown => Source.IsSnapshotStateUnknown;

    /// <summary>Last hit tick per statement (0 = not executed). For the tight loop of the rollup.</summary>
    public ReadOnlySpan<ulong> LastHitByStatement => _lastHitByStatement;

    /// <summary>Statements being stopped at (held). The immutable dictionary is replaced whole, so a reader that takes the reference once reads a consistent state.</summary>
    public IReadOnlyDictionary<int, HeldStatement> Held => Volatile.Read(ref _held);

    /// <summary>The last wait per statement (waited of a finite WaitPoint). Replacement of an immutable dictionary like Held, and like the last hit it does not disappear.</summary>
    public IReadOnlyDictionary<int, WaitedStatement> Waited => Volatile.Read(ref _waited);

    /// <summary>The judgment of applying the intent to the coordinate system of this build (binding and compile feedback). Replacement of an immutable value.</summary>
    public ProjectObservationConfigurationStatus ObservationConfigurationStatus => Volatile.Read(ref Current._observationConfigurationStatus);

    /// <summary>Cumulative number of Execution Facts discarded in this run (Observation Loss carried by ticks = the part of the debuggee side and of tick processing in the debugger).</summary>
    public long LossCount => Volatile.Read(ref Current._lossCount);

    private ProjectSource Source => Volatile.Read(ref Current._source);

    /// <summary>Drift of the file between the current disk and build time. None if out of range.</summary>
    public SourceDrift SourceDriftOf(int fileIndex)
    {
        var driftByFile = Source.DriftByFile;
        return (uint)fileIndex < (uint)driftByFile.Length ? driftByFile[fileIndex] : SourceDrift.None;
    }

    /// <summary>Whether the source of that time for the file is in the Build Snapshot (false if there is no storage location).</summary>
    public bool IsInBuildSnapshot(int fileIndex)
    {
        var source = Source;
        return source.BuildSnapshotDirectory != null
               && !((uint)fileIndex < (uint)source.NotInSnapshotByFile.Length && source.NotInSnapshotByFile[fileIndex]);
    }

    /// <summary>Takes in where the source is, as arrived by registration. Registration is the only source, so it is replaced whole (overwrites the provisional value from a tick that arrived first).</summary>
    public void ApplySource(ProjectSourceSnapshot source) => Volatile.Write(ref _source, ToProjectSource(source));

    /// <summary>Copies the current value of Held in Observation (an immutable dictionary, so the reference is replaced). Does not distinguish finite and infinite waits.</summary>
    public void ApplyHeld(IReadOnlyDictionary<int, HeldStatement> held) => Volatile.Write(ref _held, held);

    /// <summary>Copies the current value of the last waits folded by Observation (an immutable dictionary, so only the reference is replaced).</summary>
    public void ApplyWaited(IReadOnlyDictionary<int, WaitedStatement> waited) => Volatile.Write(ref _waited, waited);

    /// <summary>Takes in a Binding Report. An old revision of the same kind is discarded.</summary>
    /// <returns>Whether the state changed.</returns>
    public bool ApplyBinding(BindingReportSnapshot report)
    {
        var current = ObservationConfigurationStatus;
        var next = current.Bindings.With(report, InstrumentationMap.StatementMappings.Count);
        if (ReferenceEquals(next, current.Bindings))
        {
            return false;
        }

        Volatile.Write(ref _observationConfigurationStatus, current with { Bindings = next });
        return true;
    }

    /// <summary>Takes in the compile feedback of Watch Expressions. An old revision is discarded.</summary>
    /// <returns>Whether the state changed.</returns>
    public bool ApplyCompilationFeedback(ObservationConfigurationAppliedReport feedback)
    {
        var current = ObservationConfigurationStatus;
        var next = current.CompilationFeedback.With(feedback);
        if (ReferenceEquals(next, current.CompilationFeedback))
        {
            return false;
        }

        Volatile.Write(ref _observationConfigurationStatus, current with { CompilationFeedback = next });
        return true;
    }

    /// <summary>Releases all Held (end or reconnection of the run).</summary>
    public void ClearHeld()
    {
        Volatile.Write(ref _held, NoHeld);
    }

    public void AddLoss(long count)
    {
        if (count > 0)
        {
            // The writer is the single tick loop, so additions do not race, but Interlocked is used so that readers (the renderer) never see an intermediate value.
            Interlocked.Add(ref _lossCount, count);
        }
    }

    /// <summary>Ids inconsistent with the Map (out of the array range) are not recorded.</summary>
    public void RecordStatementHit(int statementId, ulong lastHitSeq)
    {
        if ((uint)statementId < (uint)_lastHitByStatement.Length)
        {
            _lastHitByStatement[statementId] = lastHitSeq;
        }
    }

    /// <summary>Last hit tick of the statement. 0 if not executed or out of range.</summary>
    public ulong LastHitSeqOfStatement(int statementId) =>
        (uint)statementId < (uint)_lastHitByStatement.Length ? _lastHitByStatement[statementId] : 0;

    /// <summary>
    /// The last value taken at the statement. null if not hit (including no Tracepoint set) or out of range. It stays after the Tracepoint is removed and after the run ends.
    /// It can be read as "the value as of the current snapshot" only when <see cref="LatestValueStatusOf"/> is <see cref="LatestTraceStatus.Recorded"/>.
    /// </summary>
    public RecordedTraceValue? LatestRecordedValueOf(int statementId) =>
        (uint)statementId < (uint)_latestRecordedValueByStatement.Length ? Volatile.Read(ref _latestRecordedValueByStatement[statementId]) : null;

    /// <summary>Copies one difference of the Latest Recorded Values folded by Observation. Ids inconsistent with the Map (out of the array range) are not recorded.</summary>
    public void RecordLatestValue(int statementId, RecordedTraceValue value)
    {
        if ((uint)statementId < (uint)_latestRecordedValueByStatement.Length)
        {
            Volatile.Write(ref _latestRecordedValueByStatement[statementId], value);
        }
    }

    /// <summary>
    /// The answer about the value of the statement as of the current snapshot (whether the value of the last execution was taken). There is one way to decide it, the same as for snapshots of Observation.
    /// "Unknown" appears only by replacing a snapshot (live increments fold every fact that arrived, so there is no discarded range).
    /// </summary>
    public LatestTraceStatus LatestValueStatusOf(int statementId) =>
        ObservationSnapshot.LatestTraceStatusFor(LastHitSeqOfStatement(statementId), LatestRecordedValueOf(statementId)?.TickSeq, TraceUnknownRange);

    /// <summary>
    /// The answer for the group of statements with the same start. Compares the tick last executed within the group with the tick of the value last taken within the group
    /// (they share one value recording, so if only one of them was executed, comparing per statement would read a value that was taken as "not taken").
    /// </summary>
    public LatestTraceStatus LatestValueStatusOfStart(int statementId)
    {
        var members = StatementStarts.Of(statementId);
        if (members.Length <= 1)
        {
            return LatestValueStatusOf(statementId);
        }

        ulong? recorded = null;
        foreach (var member in members)
        {
            if (LatestRecordedValueOf(member)?.TickSeq is { } tick && (recorded is null || tick > recorded))
            {
                recorded = tick;
            }
        }

        return ObservationSnapshot.LatestTraceStatusFor(LastHitSeqOfStart(statementId), recorded, TraceUnknownRange);
    }

    /// <summary>The tick at which the group of statements with the same start was last executed. 0 if not executed.</summary>
    public ulong LastHitSeqOfStart(int statementId)
    {
        var members = StatementStarts.Of(statementId);
        if (members.Length <= 1)
        {
            return LastHitSeqOfStatement(statementId);
        }

        ulong lastHit = 0;
        foreach (var member in members)
        {
            lastHit = Math.Max(lastHit, LastHitSeqOfStatement(member));
        }

        return lastHit;
    }

    /// <summary>Copies the whole Observation Snapshot of tick T (seek). Replaces the accumulation of both layers, Held, and Waited Statements, and makes statements not in the Map (the part longer than the snapshot) not executed.</summary>
    /// <remarks>
    /// It writes to the same fields as the live incremental application (<see cref="RecordStatementHit"/> / <see cref="RecordLatestValue"/> / <see cref="ApplyHeld"/>), so
    /// Projections do not know the source ("pass through the same form, never through the same channel" in observation-store.md「Recording の読み取り」).
    /// </remarks>
    public void ApplySnapshot(ObservationSnapshot snapshot)
    {
        var count = Math.Min(snapshot.StatementCount, _lastHitByStatement.Length);
        var lastHit = snapshot.LastHitByStatement;

        for (var statementId = 0; statementId < _lastHitByStatement.Length; statementId++)
        {
            _lastHitByStatement[statementId] = statementId < count ? lastHit[statementId] : 0;
            Volatile.Write(ref _latestRecordedValueByStatement[statementId], statementId < count ? snapshot.LatestTraceOf(statementId) : null);
        }

        ApplyHeld(snapshot.Held);
        ApplyWaited(snapshot.Waited);
        Volatile.Write(ref _traceUnknownRange, snapshot.TraceUnknownRange is { } range ? range : null);

        // The lengths of the snapshot and the Map differ only by an inconsistency in RTD itself. Mark it coarsely so that the filled-in "not executed" does not look like a fact.
        SetDisplayGap(snapshot.StatementCount != _lastHitByStatement.Length ? ProjectDisplayGap.InternalInconsistency : null);
    }

    /// <summary>
    /// There is no record of this project at the tick sought to (outside the recorded range of the project). If the values of the previous tick were kept, they would look like those of the current tick, so
    /// the accumulation of both layers, Held, and Waited Statements are cleared, and an out-of-range mark is put on it.
    /// </summary>
    public void ClearOutsideRecordedRange()
    {
        for (var statementId = 0; statementId < _lastHitByStatement.Length; statementId++)
        {
            _lastHitByStatement[statementId] = 0;
            Volatile.Write(ref _latestRecordedValueByStatement[statementId], null);
        }

        ApplyHeld(NoHeld);
        ApplyWaited(NoWaited);
        Volatile.Write(ref _traceUnknownRange, null);
        SetDisplayGap(ProjectDisplayGap.OutsideRecordedRange);
    }

    /// <summary>
    /// In the current snapshot, the tick range of hits that could not be folded because their value recordings were discarded (when looking inside a range whose records Layer 2 discarded at its own memory limit). null if there is none.
    /// For a statement whose last hit is in this range, whether the value of the last execution was taken is "unknown" (<see cref="LatestValueStatusOf"/>).
    /// </summary>
    public TickSeqRange? TraceUnknownRange => Volatile.Read(ref _traceUnknownRange) is TickSeqRange range ? range : null;

    // The value is 2 words, so it is boxed and kept consistent by replacing the reference.
    private object? _traceUnknownRange;

    /// <summary>Whether anything is missing in the current display (the position sought to is outside the recorded range of this project, the snapshot and the Map are inconsistent). null if nothing is.</summary>
    public ProjectDisplayGap? DisplayGap
    {
        get
        {
            var gap = Volatile.Read(ref _displayGap);
            return gap < 0 ? null : (ProjectDisplayGap)gap;
        }
    }

    // -1 = none. enum? cannot be written with Volatile, so it is held as an int.
    private int _displayGap = -1;

    private void SetDisplayGap(ProjectDisplayGap? gap) => Volatile.Write(ref _displayGap, gap is { } value ? (int)value : -1);

    /// <summary>Drift and the files not in the snapshot arrive by relative file path, so they are copied into Map order (fileIndex). Paths not in the Map are discarded (files that were not subject to comparison).</summary>
    private ProjectSource ToProjectSource(ProjectSourceSnapshot source)
    {
        var fileMappings = InstrumentationMap.FileMappings;
        var driftByFile = new SourceDrift[fileMappings.Count];
        var notInSnapshotByFile = new bool[fileMappings.Count];
        var notInSnapshot = source.NotInSnapshot is { Count: > 0 } files ? files.ToHashSet(StringComparer.Ordinal) : null;
        for (var fileIndex = 0; fileIndex < fileMappings.Count; fileIndex++)
        {
            var relativePath = fileMappings[fileIndex].FileRelativePath;
            foreach (var drift in source.Drifts)
            {
                if (string.Equals(drift.FileRelativePath, relativePath, StringComparison.Ordinal))
                {
                    driftByFile[fileIndex] = drift.Kind;
                }
            }

            notInSnapshotByFile[fileIndex] = notInSnapshot?.Contains(relativePath) == true;
        }

        return new ProjectSource(source.RootPath, source.BuildSnapshotDirectory, driftByFile, notInSnapshotByFile, source.IsSnapshotStateUnknown);
    }
}
