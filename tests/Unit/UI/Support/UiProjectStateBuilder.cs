using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Support;

/// <summary>Builds observation state for Projection tests (a run with 1 project). For making by hand states that are hard to produce by running (boundary ages, cooled statements, nested spans).</summary>
internal sealed class UiProjectStateBuilder
{
    private readonly List<FileMapping> _files = [];
    private readonly List<StatementMapping> _statements = [];
    private readonly Dictionary<int, ulong> _statementHits = [];
    private readonly List<SourceFileDriftSnapshot> _drifts = [];
    private readonly Dictionary<int, HeldStatement> _held = [];
    private readonly Dictionary<int, WaitedStatement> _waited = [];
    private readonly List<BindingReportSnapshot> _bindings = [];
    private readonly List<ObservationConfigurationAppliedReport> _feedbacks = [];
    private readonly List<(int StatementId, RecordedTraceValue Value)> _latestValues = [];
    private readonly List<(ScreenshotCoverageState State, string Title)> _screenshotCoverage = [];

    private ulong _tickSeq = 100;
    private string _projectStableKey = InstrumentationMapFactory.DefaultProjectStableKey;
    private string _rootPath = @"C:\test";
    private string? _buildSnapshotDirectory;
    private IReadOnlyList<string>? _notInSnapshot;
    private bool _isSnapshotStateUnknown;

    public UiProjectStateBuilder WithFile(string relativePath)
    {
        _files.Add(InstrumentationMapFactory.File(relativePath));
        return this;
    }

    /// <summary>Adds one method to file index <paramref name="fileIndex"/> (the order gives the methodIndex numbers).</summary>
    public UiProjectStateBuilder WithMethod(int fileIndex, string name, int statementId)
    {
        _files[fileIndex].MethodMappings.Add(InstrumentationMapFactory.Method(name, statementId));
        return this;
    }

    /// <summary>Adds one statement of file index <paramref name="fileIndex"/> (with a line range; column 0 = the whole line). <paramref name="locals"/> are the names of the Locals in the Map.</summary>
    public UiProjectStateBuilder WithStatement(int fileIndex, int startLine, int endLine, int startColumn = 0, int endColumn = 0, int methodIndex = 0, string[]? locals = null)
    {
        _statements.Add(InstrumentationMapFactory.Statement(
            fileId: fileIndex, methodId: methodIndex, startLine: startLine, endLine: endLine, startColumn: startColumn, endColumn: endColumn,
            locals: locals?.Select(name => new LocalMapping { Name = name, StaticTypeId = null }).ToList()));

        return this;
    }

    public UiProjectStateBuilder AtTick(ulong tickSeq)
    {
        _tickSeq = tickSeq;
        return this;
    }

    public UiProjectStateBuilder WithStatementHitAt(int statementId, ulong lastHitSeq)
    {
        _statementHits[statementId] = lastHitSeq;
        return this;
    }

    /// <summary>Makes the statement held (threads stopped at an infinite WaitPoint). The hold starts at the Unix epoch.</summary>
    public UiProjectStateBuilder WithHeld(int statementId, params int[] threadIds)
    {
        int[] threads = threadIds.Length == 0 ? [1] : threadIds;
        _held[statementId] = new HeldStatement(statementId, [.. threads.Select(thread => new HeldThread(thread, 0, DateTimeOffset.UnixEpoch, LimitMs: null, StartSeq: 1))], DateTimeOffset.UnixEpoch);
        return this;
    }

    /// <summary>Holds threads at the statement (one limit is one thread; null = infinite, a value = the finite limit in ms; thread numbers run from 1). The hold starts at the Unix epoch.</summary>
    public UiProjectStateBuilder WithHeldLimits(int statementId, params int?[] limitsMs)
    {
        _held[statementId] = new HeldStatement(statementId, [.. limitsMs.Select((limit, i) => new HeldThread(i + 1, 0, DateTimeOffset.UnixEpoch, limit, StartSeq: 1))], DateTimeOffset.UnixEpoch);
        return this;
    }

    /// <summary>The fact that the statement waited at a finite WaitPoint at tick <paramref name="tickSeq"/> (waited). The wait starts at the Unix epoch.</summary>
    public UiProjectStateBuilder WithWaited(int statementId, ulong tickSeq, int waitMs = 300, int threadId = 1)
    {
        _waited[statementId] = new WaitedStatement(statementId, tickSeq, threadId, waitMs, DateTimeOffset.UnixEpoch);
        return this;
    }

    /// <summary>The Latest Recorded Value (snapshot) of the statement. The tick and the thread are 100 / 1 by default.</summary>
    public UiProjectStateBuilder WithLatestValue(int statementId, params VariableNode[] variables) =>
        WithLatestValue(statementId, tickSeq: 100, threadId: 1, variables);

    public UiProjectStateBuilder WithLatestValue(int statementId, ulong tickSeq, int threadId, params VariableNode[] variables) =>
        WithLatestHit(statementId, variables, [], tickSeq, threadId);

    /// <summary>Places the Latest Recorded Value of the statement with Locals and the evaluation results of Watch Expressions (the record has the origin).</summary>
    public UiProjectStateBuilder WithLatestHit(int statementId, VariableNode[] variables, VariableNode[] watchExpressions, ulong tickSeq = 100, int threadId = 1, bool localsNotRecorded = false)
    {
        var hit = new TraceHitEntry(Guid.Empty, statementId, threadId, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), variables)
        {
            WatchExpressions = watchExpressions,
            LocalsNotRecorded = localsNotRecorded,
        };
        _latestValues.Add((statementId, new RecordedTraceValue(tickSeq, hit)));
        return this;
    }

    /// <summary>Places the `Screenshot Coverage` (run × project) of this project. Like `Held`, a copy of the current value that the run has.</summary>
    public UiProjectStateBuilder WithScreenshotCoverage(ScreenshotCoverageState state, string targetTitle = "")
    {
        _screenshotCoverage.Add((state, targetTitle));
        return this;
    }

    /// <summary>A binding report of a configuration kind (revision 1).</summary>
    public UiProjectStateBuilder WithBinding(ObservationConfigurationKind kind, params BindingEntrySnapshot[] entries)
    {
        _bindings.Add(new BindingReportSnapshot(kind, Revision: 1, ProjectStableKey: "src/App", Guid.Empty, entries));
        return this;
    }

    /// <summary>
    /// The snapshot of seeking into the range (tick 1) after Layer 2 discarded the records of ticks 1 to 2 by its own memory limit.
    /// The last hit of statement #0 (tick 1) is in the range that cannot be folded, so passing it to <c>RunProjectState.ApplySnapshot</c> makes the "unknown" state
    /// (<c>LatestValueStatusOf</c> = Unknown, <c>TraceUnknownRange</c> = [1, 1]).
    /// </summary>
    public static ObservationSnapshot DroppedTraceSnapshot()
    {
        var evicting = TraceHit(statementId: 1, new string('v', 200));
        var recorder = CreateRecorder(traceMemoryLimitBytes: TraceBytesOf(evicting) + 1);

        recorder.Record([0b01], 1, DateTimeOffset.UnixEpoch.AddMilliseconds(100));
        recorder.RecordTraceTick(1, DateTimeOffset.UnixEpoch.AddMilliseconds(100), [TraceHit(statementId: 0, "dropped")], []);
        recorder.Record([0b10], 2, DateTimeOffset.UnixEpoch.AddMilliseconds(200));
        recorder.RecordTraceTick(2, DateTimeOffset.UnixEpoch.AddMilliseconds(200), [TraceHit(statementId: 1, "small")], []);
        recorder.Record([0b10], 3, DateTimeOffset.UnixEpoch.AddMilliseconds(300));
        recorder.RecordTraceTick(3, DateTimeOffset.UnixEpoch.AddMilliseconds(300), [evicting], []);

        return recorder.CaptureSnapshot(1)!;
    }

    /// <summary>A snapshot with the given number of statements, in which statement #0 was executed at tick 1 (makes snapshots whose length matches or does not match the Map).</summary>
    public static ObservationSnapshot HitSnapshot(int statementCount)
    {
        var recorder = CreateRecorder(traceMemoryLimitBytes: 1 << 20, statementCount);
        recorder.Record([0b01], 1, DateTimeOffset.UnixEpoch.AddMilliseconds(100));
        return recorder.CaptureSnapshot(1)!;
    }

    private static ProjectFlightRecorder CreateRecorder(long traceMemoryLimitBytes, int statementCount = 2) =>
        new(statementCount, new FlightRecorderRetention(RingTicks: 64, MemoryLimitBytes: 1 << 20, traceMemoryLimitBytes, CheckpointIntervalTicks: 0));

    private static long TraceBytesOf(TraceHitEntry hit)
    {
        var probe = CreateRecorder(traceMemoryLimitBytes: 1 << 20);
        probe.RecordTraceTick(1, DateTimeOffset.UnixEpoch, [hit], []);
        return probe.TraceBytes;
    }

    private static TraceHitEntry TraceHit(int statementId, string summary) =>
        new(Guid.Empty, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.String", summary, VariableKind.String, [])]);

    /// <summary>Bound for one row of the current set (an expression for a Watch Expression).</summary>
    public static BindingEntrySnapshot Bound(int statementId, string? expression = null) =>
        new(statementId, expression, ObservationConfigurationEntryBindingStatus.Bound, Reason: null);

    public static BindingEntrySnapshot Unbound(int statementId, string? expression = null) =>
        new(statementId, expression, ObservationConfigurationEntryBindingStatus.Unbound, Reason: "statement not in map");

    public static BindingEntrySnapshot Invalid(int statementId, string? expression = null) =>
        new(statementId, expression, ObservationConfigurationEntryBindingStatus.Invalid, Reason: "duplicate row");

    /// <summary>The compile feedback of Watch Expressions (revision 1; the run id / BuildId are filled in by Build()).</summary>
    public UiProjectStateBuilder WithCompilationFeedback(params TraceValueExpressionCompilationResult[] results)
    {
        _feedbacks.Add(new ObservationConfigurationAppliedReport(Guid.Empty, Guid.Empty, _projectStableKey, Revision: 1, AppliedTickSeq: 0, results));
        return this;
    }

    /// <summary>The stable key of the project. If empty, a project built without the `.rtd` marker (cannot be named from configuration).</summary>
    public UiProjectStateBuilder WithProjectStableKey(string projectStableKey)
    {
        _projectStableKey = projectStableKey;
        return this;
    }

    /// <summary>The source locations. If the storage location of the snapshot is null, the state of reading the current disk (rootPath).</summary>
    public UiProjectStateBuilder WithSource(string rootPath, string? buildSnapshotDirectory)
    {
        _rootPath = rootPath;
        _buildSnapshotDirectory = buildSnapshotDirectory;
        return this;
    }

    /// <summary>The files whose source at that time is not in the Build Snapshot (relative paths in the Map), and whether the state of the copy cannot be read.</summary>
    public UiProjectStateBuilder WithSnapshotGaps(IReadOnlyList<string> notInSnapshot, bool isSnapshotStateUnknown = false)
    {
        _notInSnapshot = notInSnapshot;
        _isSnapshotStateUnknown = isSnapshotStateUnknown;
        return this;
    }

    public UiProjectStateBuilder WithDrift(string fileRelativePath, SourceDrift kind)
    {
        _drifts.Add(new SourceFileDriftSnapshot(fileRelativePath, kind));
        return this;
    }

    /// <summary>A run with 1 project. The run has the tick (<see cref="RunState.TickSeq"/>).</summary>
    public RunState Build()
    {
        var map = InstrumentationMapFactory.Map(projectStableKey: _projectStableKey, projectName: "TestProject", files: _files, statements: _statements);

        var project = new RunProjectState(
            Guid.NewGuid(), "TestProject", map, new ProjectSourceSnapshot(_rootPath, _buildSnapshotDirectory, _drifts, _notInSnapshot, _isSnapshotStateUnknown));

        foreach (var (statementId, lastHitSeq) in _statementHits)
        {
            project.RecordStatementHit(statementId, lastHitSeq);
        }

        project.ApplyHeld(_held);
        project.ApplyWaited(_waited);

        foreach (var (statementId, value) in _latestValues)
        {
            project.RecordLatestValue(statementId, value);
        }

        foreach (var binding in _bindings)
        {
            project.ApplyBinding(binding with { BuildId = project.BuildId });
        }

        foreach (var feedback in _feedbacks)
        {
            project.ApplyCompilationFeedback(feedback with { BuildId = project.BuildId });
        }

        var run = new RunState(
            Guid.NewGuid(),
            new RunSummary(
                ProcessId: 1234,
                ProcessName: "ConsoleApp1",
                MachineName: "TESTHOST",
                EntryAssemblyName: "ConsoleApp1",
                UserLabel: string.Empty,
                StartedAt: DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(project.BuildId, () => project);
        run.AdvanceTick(_tickSeq, DateTimeOffset.UnixEpoch);

        foreach (var (state, title) in _screenshotCoverage)
        {
            var key = new ScreenshotCoverageKey(run.RunId, _projectStableKey);
            run.ApplyScreenshotCoverage(key, new ScreenshotCoverage(key, state, title, _tickSeq, DateTimeOffset.UnixEpoch));
        }

        return run;
    }
}
