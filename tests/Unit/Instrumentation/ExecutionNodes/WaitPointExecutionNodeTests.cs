using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Public;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ExecutionNodes;

/// <summary>
/// Wait events and Execution Nodes: a method with a WaitPoint also becomes a node, and a wait event (start, end)
/// points at the node that was running on that thread at that time (the iteration node inside a loop). The rules are the same as for hits.
/// </summary>
/// <remarks>The current node is per-thread state, so each test returns to no node at the end.</remarks>
public sealed class WaitPointExecutionNodeTests : IDisposable
{
    // Method A (entry 0): 1 = body. Method B (entry 2): 3 = head statement of the loop, 4 = loop body. Method C (entry 5): 6 = body. 7 is code that does not become a node.
    private const int EntryA = 0;
    private const int BodyA = 1;
    private const int EntryB = 2;
    private const int HeadB = 3;
    private const int BodyB = 4;
    private const int EntryC = 5;
    private const int BodyC = 6;

    private readonly ProjectRuntimeRepository _repository = new();
    private readonly TraceEventBuffer _traceEventBuffer = new();
    private readonly WaitPointGateController _gates;
    private readonly ProjectRuntimeState _projectState;
    private readonly TestProjectRuntimeInstance _runtimeInstance = new();
    private readonly DebuggeeRuntimeOrchestrator _orchestrator;

    public WaitPointExecutionNodeTests()
    {
        int[] entryOfStatement = [EntryA, EntryA, EntryB, EntryB, EntryB, EntryC, EntryC, -1];
        var map = InstrumentationMapFactory.Map(
            projectName: "TestProject",
            statements: [.. entryOfStatement.Select((entry, id) => InstrumentationMapFactory.Statement(
                executionNodeEntryStatementId: entry,
                loopId: id is HeadB or BodyB ? 0 : -1))],
            loops: [InstrumentationMapFactory.Loop(HeadB)]);
        _projectState = _repository.Register(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null));
        _runtimeInstance.BindRuntimeState(_projectState);
        _gates = DebuggeeRuntimeGraphFactory.CreateGateController(_traceEventBuffer);
        _orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceEventBuffer, _gates);
        ExecutionNodeContext.Current = null;
    }

    public void Dispose()
    {
        _gates.Dispose();
        ExecutionNodeContext.Current = null;
    }

    /// <summary>The entry mark means "there is a Tracepoint or a WaitPoint somewhere in the method". The two configurations arrive separately, so whichever arrives, the mark is the combination.</summary>
    [Fact]
    public void EntryMarks_ShouldFollowTracepointsAndWaitPoints_WhicheverArrives()
    {
        var entries = _runtimeInstance.ExecutionNodeEntries!;

        ApplyWaitPoints(new WaitPointRuntimeEntry(BodyB, 1));
        Assert.Equal((false, true, false), (entries.IsEntry(EntryA), entries.IsEntry(EntryB), entries.IsEntry(EntryC)));

        // The wait marks remain even when Tracepoints arrive
        _projectState.ApplyTracepointSnapshot([1 << BodyA]);
        Assert.Equal((true, true, false), (entries.IsEntry(EntryA), entries.IsEntry(EntryB), entries.IsEntry(EntryC)));

        // The Tracepoint marks remain even when the waits are replaced. An entry that does not wait (0 ms) and a statement outside the Map are not counted
        ApplyWaitPoints(new WaitPointRuntimeEntry(BodyC, Timeout.Infinite), new WaitPointRuntimeEntry(BodyB, 0), new WaitPointRuntimeEntry(99, 1));
        Assert.Equal((true, false, true), (entries.IsEntry(EntryA), entries.IsEntry(EntryB), entries.IsEntry(EntryC)));

        _projectState.ApplyTracepointSnapshot([0]);
        Assert.Equal((false, false, true), (entries.IsEntry(EntryA), entries.IsEntry(EntryB), entries.IsEntry(EntryC)));
    }

    /// <summary>The fail-open on disconnection empties the wait configuration. A method that was a node only because of a wait no longer becomes a node.</summary>
    [Fact]
    public void EntryMarks_ShouldDropWaitPoints_WhenTheChannelDisconnects()
    {
        var entries = _runtimeInstance.ExecutionNodeEntries!;
        ApplyWaitPoints(new WaitPointRuntimeEntry(BodyB, 1));
        _projectState.ApplyTracepointSnapshot([1 << BodyA]);

        _orchestrator.OnObservationChannelDisconnected();

        Assert.Equal((true, false), (entries.IsEntry(EntryA), entries.IsEntry(EntryB)));
    }

    /// <summary>
    /// A (Tracepoint) → B (wait only) → C (Tracepoint): a method with only a wait also becomes a node, and the parent of C is B. The wait events point at the node of B.
    /// </summary>
    [Fact]
    public void MethodWithOnlyAWaitPoint_ShouldBeANodeBetweenItsCallerAndCallee_AndItsWaitShouldPointAtIt()
    {
        _projectState.ApplyTracepointSnapshot([(1 << BodyA) | (1 << BodyC)]);
        ApplyWaitPoints(new WaitPointRuntimeEntry(EntryB, 1));
        Assert.True(_runtimeInstance.ExecutionNodeEntries!.IsEntry(EntryB));

        var nodeA = Enter(EntryA, out var tokenA);
        var nodeB = Enter(EntryB, out var tokenB);
        _orchestrator.ApplyWaitPoint(EntryB, _runtimeInstance);
        var nodeC = Enter(EntryC, out var tokenC);
        _orchestrator.RecordTraceValues(BodyC, _runtimeInstance, []);
        InstrumentationFacade.ExitExecutionNode(tokenC);
        InstrumentationFacade.ExitExecutionNode(tokenB);
        InstrumentationFacade.ExitExecutionNode(tokenA);

        Assert.Equal((nodeA, nodeB), (nodeB.Parent, nodeC.Parent));
        var records = _traceEventBuffer.DrainAll().Records;
        Assert.Equal([TraceEventKind.WaitStart, TraceEventKind.WaitEnd, TraceEventKind.Hit], records.Select(record => record.Kind));
        Assert.Equal([nodeB, nodeB, nodeC], records.Select(record => record.ExecutionNode));
    }

    /// <summary>A wait inside a loop points at the current iteration node (made if there is none). It is the same node as the hits of the same iteration, and the next iteration is another node.</summary>
    [Fact]
    public void WaitInsideALoop_ShouldPointAtTheIterationNode_SharedWithTheHitsOfThatIteration()
    {
        _projectState.ApplyTracepointSnapshot([1 << BodyB]);
        ApplyWaitPoints(new WaitPointRuntimeEntry(BodyB, 1));
        var method = Enter(EntryB, out var token);

        method.AdvanceLoop(slot: 0, loopCount: 1, descendantCount: 0);
        _orchestrator.RecordTraceValues(BodyB, _runtimeInstance, []);
        _orchestrator.ApplyWaitPoint(BodyB, _runtimeInstance);
        method.AdvanceLoop(slot: 0, loopCount: 1, descendantCount: 0);
        _orchestrator.ApplyWaitPoint(BodyB, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(token);

        var records = _traceEventBuffer.DrainAll().Records;
        var hitNode = Assert.Single(records, record => record.Kind == TraceEventKind.Hit).ExecutionNode!;
        var waits = records.Where(record => record.Kind == TraceEventKind.WaitStart).ToList();
        Assert.Same(hitNode, waits[0].ExecutionNode);
        Assert.Equal(
            [(method, HeadB, 1L), (method, HeadB, 2L)],
            waits.Select(wait => (wait.ExecutionNode!.Parent, wait.ExecutionNode.EntryStatementId, wait.ExecutionNode.Iteration)));
    }

    /// <summary>
    /// The moment of switching: a call that was already running before the wait was placed is not a node. A wait inside it points at the outer node (no node if there is none).
    /// </summary>
    [Fact]
    public void WaitInACallThatStartedBeforeTheWaitPointWasPlaced_ShouldPointAtTheOuterNode()
    {
        _projectState.ApplyTracepointSnapshot([1 << BodyA]);
        var nodeA = Enter(EntryA, out var tokenA);

        // B is already running (no node). A wait is placed there
        ApplyWaitPoints(new WaitPointRuntimeEntry(BodyB, 1));
        _orchestrator.ApplyWaitPoint(BodyB, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(tokenA);
        _orchestrator.ApplyWaitPoint(BodyB, _runtimeInstance);

        Assert.Equal(
            [nodeA, ExecutionNode.Root],
            _traceEventBuffer.DrainAll().Records.Where(record => record.Kind == TraceEventKind.WaitStart).Select(wait => wait.ExecutionNode));
    }

    /// <summary>The start and the end of a wait point at the same node (the node is looked up only once, before waiting).</summary>
    [Fact]
    public async Task StartAndEnd_ShouldPointAtTheSameNode()
    {
        ApplyWaitPoints(new WaitPointRuntimeEntry(BodyB, Timeout.Infinite));
        ExecutionNode? node = null;
        var waiter = BlockingWaiter.Start(
            () =>
            {
                var token = _orchestrator.EnterExecutionNode(EntryB, _runtimeInstance)!;
                var method = ExecutionNodeContext.Current!;
                method.AdvanceLoop(slot: 0, loopCount: 1, descendantCount: 0);
                _orchestrator.ApplyWaitPoint(BodyB, _runtimeInstance);

                // Even if the iteration advances after the release, the node of the release event stays the node from when the thread was held
                method.AdvanceLoop(slot: 0, loopCount: 1, descendantCount: 0);
                node = _projectState.ResolveHitNode(BodyB, method);
                InstrumentationFacade.ExitExecutionNode(token);
                ExecutionNodeContext.Current = null;
            },
            TestContext.Current.CancellationToken);

        var collector = new WaitEventCollector(_traceEventBuffer);
        var start = collector.WaitForStart();
        ApplyWaitPoints();
        await waiter;
        var end = Assert.Single(collector.DrainEnds());

        Assert.Same(start.ExecutionNode, end.ExecutionNode);
        Assert.Equal(1L, start.ExecutionNode!.Iteration);
        Assert.Equal(2L, node!.Iteration);
        Assert.True(start.MonotonicTimestamp <= end.MonotonicTimestamp);
    }

    private ExecutionNode Enter(int entryStatementId, out ExecutionNode token)
    {
        token = _orchestrator.EnterExecutionNode(entryStatementId, _runtimeInstance)!;
        return ExecutionNodeContext.Current!;
    }

    // The same order as applying the configuration (gate → configuration)
    private void ApplyWaitPoints(params WaitPointRuntimeEntry[] entries)
    {
        _gates.ApplySnapshot(_projectState, entries);
        _projectState.ApplyWaitPointSnapshot(entries);
    }
}
