using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Unity;

namespace RealtimeDebugger.Tests.RealEnvironment.Unity;

/// <summary>
/// Observations reach the debugger from the debuggee inside Unity (Play in the Editor, Mono / IL2CPP Player).
/// Starts Unity in batchmode, and observes <c>Assembly-CSharp</c>, instrumented by the ILPostProcessor, with a debugger started inside the test.
/// </summary>
/// <remarks>
/// It needs a Unity installation (for IL2CPP, "Windows Build Support (IL2CPP)" and MSVC), and does not run while an Editor has the Unity project open.
/// What it observes is the local variable <c>elapsed</c> of <c>RedEnemyTank.MoveFor</c> (passed every frame by patrolling even without input. The type name of float in the Map is
/// <c>System.Single, netstandard</c>, and IL2CPP has no <c>netstandard</c>, so it cannot be looked up by name, but the instrumented code returns the type from its number).
/// </remarks>
[Collection(UnityCollection.Name)]
public sealed class UnityObservationTests
{
    private const string ObservedMethod = "RedEnemyTank.MoveFor";
    private const string ObservedLocal = "elapsed";

    // A synchronous method that MoveFor (a coroutine) calls every frame. Used to check the tree
    private const string CalledMethod = "RedEnemyTank.Resolve";

    // How long to keep Playing until the observation has been checked. After the check, the test waits for the Editor to close by itself once this time passes
    private const int EditorPlaySeconds = 30;

    private static readonly string ObservationUrl = TestPorts.WebSocketUrl(TestPorts.UnityRealEnvironment);

    [Fact(Explicit = true)]
    public async Task EditorPlay_ShouldBeObserved()
    {
        var ct = TestContext.Current.CancellationToken;
        var project = UnityProject.Locate();
        await using var debugger = await StartDebuggerAsync(ct);

        await using var editor = UnityBatch.StartPlayMode(project, ObservationUrl, EditorPlaySeconds);
        await editor.WaitForPlayStartAsync(ct);

        await AssertObservedAsync(debugger, "Unity", ct);
        await editor.WaitForExitAsync(ct);
    }

    [Fact(Explicit = true)]
    public Task MonoPlayer_ShouldBeObserved() => AssertPlayerObservedAsync(UnityBackend.Mono);

    [Fact(Explicit = true)]
    public Task Il2CppPlayer_ShouldBeObserved() => AssertPlayerObservedAsync(UnityBackend.Il2Cpp);

    // There is only one Player Map, that of the latest build, so the Player is started right after the build
    private static async Task AssertPlayerObservedAsync(UnityBackend backend)
    {
        var ct = TestContext.Current.CancellationToken;
        var project = UnityProject.Locate();
        await UnityBatch.BuildPlayerAsync(project, backend, instrument: true, ct);

        await using var debugger = await StartDebuggerAsync(ct);
        await using var player = UnityPlayerProcess.Start(project, backend, ObservationUrl);

        await AssertObservedAsync(debugger, "UnityDebuggee", ct);
    }

    private static async Task<DebuggerHost> StartDebuggerAsync(CancellationToken ct)
    {
        var debugger = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.UnityRealEnvironment });
        await debugger.StartAsync(ct);
        return debugger;
    }

    /// <summary>Checks in the order: registration (with the Map) → the Tracepoint value → Inspect of the local variable → the Execution Tree.</summary>
    private static async Task AssertObservedAsync(DebuggerHost debugger, string processName, CancellationToken ct)
    {
        var (process, gameProject) = await TestWait.UntilAsync(
            () => FindGameProject(debugger, processName),
            found => found.Project is not null,
            $"{processName} registered {UnityProject.GameAssemblyName} with its Instrumentation Map",
            ct);
        Assert.Equal(UnityProject.GameProjectStableKey, gameProject!.ProjectStableKey);

        var statementId = GameMap.FindStatementCapturing(gameProject, ObservedMethod, ObservedLocal);
        // The type name points at the compile-time reference (a facade). Inspect works even on IL2CPP because the type is received by number, not by name
        var map = gameProject.InstrumentationMap!;
        var staticTypeId = map.StatementMappings[statementId].Locals.Single(variable => variable.Name == ObservedLocal).StaticTypeId;
        Assert.Equal("System.Single, netstandard", map.StaticTypes[staticTypeId!.Value]);

        // Omits the anchor and has the debugger add it from the connected build
        var acceptance = await debugger.PutObservationSetRowAsync(
            ObservationSet.DefaultId, new ObservationSetRow(gameProject.ProjectStableKey, statementId, TraceIntent.On, Wait: null, Anchor: null), ct);
        Assert.True(acceptance.IsAccepted);

        // The Unity debuggee also reports back that it has finished applying the revision that was put (the same in the Editor, Mono and IL2CPP)
        var applied = await TestWait.UntilAsync(
            () => debugger.GetObservationConfiguration().AppliedReports.FirstOrDefault(report =>
                report.RunId == process!.RunId && report.BuildId == gameProject.BuildId && report.Revision >= acceptance.Revision),
            report => report != null,
            $"{processName} reported that it applied configuration revision {acceptance.Revision}",
            ct);
        Assert.Empty(applied!.WatchExpressionResults);

        var recorded = await TestWait.UntilAsync(
            () => gameProject.LatestRecordedValueOf(statementId),
            value => value != null,
            $"Tracepoint value of {ObservedMethod} recorded",
            ct);
        var elapsed = Assert.Single(recorded!.Hit.Locals, variable => variable.Name == ObservedLocal);
        Assert.Equal(VariableKind.Primitive, elapsed.Kind);

        var inspected = await debugger.InspectTraceValueAsync(process!.RunId, gameProject.BuildId, statementId, ObservedLocal, cancellationToken: ct);
        Assert.Equal(InspectResponseStatus.Success, inspected.Status);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, inspected.CompilationResult?.Status);
        Assert.Equal(VariableKind.Primitive, inspected.Result?.Kind);

        await AssertLinqInspectedAsync(debugger, process.RunId, gameProject.BuildId, statementId, ct);
        await AssertExecutionTreeAsync(debugger, process, gameProject, statementId, ct);
    }

    /// <summary>
    /// Lambdas in expressions and <c>System.Linq.Enumerable</c> give the same values inside Unity too. The IL2CPP Player strips unused methods, so
    /// ones the game code does not call (<c>Skip</c>, <c>TakeLast</c>, <c>OfType</c>) are chosen (in an instrumented Player, the package keeps them).
    /// </summary>
    private static async Task AssertLinqInspectedAsync(DebuggerHost debugger, Guid runId, Guid buildId, int statementId, CancellationToken ct)
    {
        (string Expression, string Summary)[] cases =
        [
            ("System.Linq.Enumerable.Range(0, 10).Skip(7).TakeLast(2).Sum()", "17"),
            ("System.Linq.Enumerable.Range(0, 10).Where(i => i % 2 == 0).Select(i => i * 10).Last()", "80"),
            ("System.Linq.Enumerable.Range(0, 10).Count(i => i > elapsed - elapsed)", "9"),
            ("System.Linq.Enumerable.Range(0, 3).Cast<object>().OfType<int>().Count()", "3"),
            ("System.Linq.Enumerable.Repeat(\"ab\", 3).Select(s => s.Length).Aggregate((a, b) => a + b)", "6"),
        ];
        foreach (var (expression, summary) in cases)
        {
            var response = await debugger.InspectTraceValueAsync(runId, buildId, statementId, expression, cancellationToken: ct);
            Assert.True(
                response.CompilationResult?.Status == TraceValueExpressionCompilationStatus.Accepted,
                $"{expression} → {response.CompilationResult?.Status}: {response.CompilationResult?.ErrorSummary}");
            Assert.True(
                response.Result?.EvaluationStatus == EvaluationStatus.Ok && response.Result.Summary == summary,
                $"{expression} → {response.Result?.EvaluationStatus}: {response.Result?.Summary} (expected {summary})");
        }

        // Assignment works inside Unity too (writes fields of a game type with their current values; the compound assignment adds 0).
        // Static properties of the engine are not chosen: setters the game does not use are stripped from the IL2CPP Player and do not exist.
        foreach (var expression in new[] { "this.HitRadius = this.HitRadius", "this._lapCount += 0", "this._lapCount++ - this._lapCount--" })
        {
            var assigned = await debugger.InspectTraceValueAsync(runId, buildId, statementId, expression, cancellationToken: ct);
            Assert.True(
                assigned.CompilationResult?.Status == TraceValueExpressionCompilationStatus.Accepted && assigned.Result?.EvaluationStatus == EvaluationStatus.Ok,
                $"{expression} → {assigned.CompilationResult?.Status}: {assigned.CompilationResult?.ErrorSummary} / {assigned.Result?.EvaluationStatus}: {assigned.Result?.Summary}");
        }

        // The last 10 of a big List can be taken without iterating from the start (1,000 elements with 100 steps; the expression that `Inspect last 10 elements` on the screen builds).
        // TakeLast in Unity's base library iterates from the start, so the evaluator replaces it with a path that reads by index.
        const string BigList = "new System.Collections.Generic.List<int>(System.Linq.Enumerable.Range(0, 1000))";
        var last = await debugger.InspectTraceValueAsync(runId, buildId, statementId, BigList + ".TakeLast(10).Sum()", steps: 100, cancellationToken: ct);
        Assert.True(
            last.Result?.EvaluationStatus == EvaluationStatus.Ok && last.Result.Summary == "9945",
            $"TakeLast → {last.CompilationResult?.Status}: {last.CompilationResult?.ErrorSummary} / {last.Result?.EvaluationStatus}: {last.Result?.Summary}");

        // The step limit works inside Unity too (the counting wrapper is made at run time by applying the type).
        var stopped = await debugger.InspectTraceValueAsync(
            runId, buildId, statementId, "System.Linq.Enumerable.Range(0, 1000).Count(i => i >= 0)", steps: 100, cancellationToken: ct);
        Assert.Equal(EvaluationStatus.StepLimitReached, stopped.Result?.EvaluationStatus);
    }

    /// <summary>
    /// The node of a coroutine (a state machine) and the node of the synchronous method called in it are connected with a loop iteration node between them. The ILPostProcessor inserts the wrapper, and the tree is the same on Mono and IL2CPP.
    /// </summary>
    /// <remarks>
    /// <c>MoveFor</c> is <c>while (elapsed &lt; seconds) { … Resolve(…); yield return null; }</c>, and does one iteration per frame.
    /// Iterations are counted across yields, so iteration nodes of the 2nd and later iterations arrive.
    /// </remarks>
    private static async Task AssertExecutionTreeAsync(
        DebuggerHost debugger, ObservedProcess process, ObservedProject gameProject, int coroutineStatementId, CancellationToken ct)
    {
        var map = gameProject.InstrumentationMap!;
        var calledStatementId = map.FileMappings
            .SelectMany(file => file.MethodMappings)
            .First(method => method.MethodName.Contains(CalledMethod, StringComparison.Ordinal))
            .StatementId;
        var coroutineEntry = map.StatementMappings[coroutineStatementId].ExecutionNodeEntryStatementId;
        var calledEntry = map.StatementMappings[calledStatementId].ExecutionNodeEntryStatementId;
        Assert.True(coroutineEntry >= 0 && calledEntry >= 0 && coroutineEntry != calledEntry);
        // Even in the IL emitted by Unity's compiler, there is no method whose loops could not be analyzed
        Assert.Empty(map.LoopUnanalyzedEntryStatementIds);
        var loopHead = map.LoopMappings[map.StatementMappings[coroutineStatementId].LoopId].HeadStatementId;

        var acceptance = await debugger.PutObservationSetRowAsync(
            ObservationSet.DefaultId, new ObservationSetRow(gameProject.ProjectStableKey, calledStatementId, TraceIntent.On, Wait: null, Anchor: null), ct);
        Assert.True(acceptance.IsAccepted);

        // The parent of the node the callee's hit points at is an iteration node (2nd or later) of the coroutine's loop, and its parent is the coroutine node (its entry is the first statement of MoveFor). They run on the same main thread
        var (called, iteration, coroutine) = await TestWait.UntilAsync(
            () =>
            {
                var records = debugger.CaptureTraceTickHistory(process.RunId, gameProject.BuildId, 1, ulong.MaxValue)?.Records ?? [];
                // The nodes are in the table of the run. From the node numbers of the hits, looks up those whose parents can be followed all the way
                var nodes = process.ExecutionNodes
                    .CollectWithAncestors(records.SelectMany(record => record.Events.OfType<TraceHitEntry>()).Select(hit => hit.ExecutionNodeId))
                    .ToDictionary(node => node.NodeId);
                return records
                    .SelectMany(record => record.Events.OfType<TraceHitEntry>())
                    .Where(hit => hit.StatementId == calledStatementId && nodes.ContainsKey(hit.ExecutionNodeId))
                    .Select(hit => nodes[hit.ExecutionNodeId])
                    .Where(node => nodes.TryGetValue(node.ParentNodeId, out var parent) && parent.Iteration >= 2 && nodes.ContainsKey(parent.ParentNodeId))
                    .Select(node => ((ExecutionNodeEntry?)node, (ExecutionNodeEntry?)nodes[node.ParentNodeId], (ExecutionNodeEntry?)nodes[nodes[node.ParentNodeId].ParentNodeId]))
                    .FirstOrDefault();
            },
            found => found.Item1 is not null,
            $"a node of {CalledMethod} under an iteration node (2nd or later) whose parent node is recorded",
            ct);
        Assert.Equal(
            (calledEntry, loopHead, coroutineEntry, 0L),
            (called!.Value.EntryStatementId, iteration!.Value.EntryStatementId, coroutine!.Value.EntryStatementId, coroutine.Value.Iteration));
        Assert.Equal(called.Value.ThreadId, coroutine.Value.ThreadId);
    }

    // In the Editor, a run for edit mode is also made before Play (closed when Play starts), so this looks at the last started among the live ones
    private static (ObservedProcess? Process, ObservedProject? Project) FindGameProject(DebuggerHost debugger, string processName)
    {
        var process = debugger.GetProcesses()
            .Where(candidate => candidate.ProcessName == processName)
            .OrderBy(candidate => candidate.RunStartedAt)
            .LastOrDefault();
        return (process, process?.FindProjects(UnityProject.GameProjectStableKey).SingleOrDefault());
    }
}
