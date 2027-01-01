using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Instrumentation.Public;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ExecutionNodes;

/// <summary>Execution Nodes inside the debuggee: the entry and exit of the wrapper swap the current node, and a hit points at a node. The number is assigned when the node is sent.</summary>
/// <remarks>
/// The current node is per-thread state, so each test returns to no node at the end (it is not carried over to the next test that runs on the same thread).
/// How the nodes to send are chosen (the resend interval, the size limit) is in <see cref="ExecutionNodeSenderTests"/>.
/// </remarks>
public sealed class ExecutionNodeRuntimeTests : IDisposable
{
    // Statements 0-3 are method A (entry 0), 4-5 are method B (entry 4), and 6-7 are code that does not become a node.
    private const int EntryA = 0;
    private const int EntryB = 4;

    private readonly ProjectRuntimeRepository _repository = new();
    private readonly TraceEventBuffer _traceHitBuffer = new();
    private readonly ProjectRuntimeState _projectState;
    private readonly TestProjectRuntimeInstance _runtimeInstance = new();

    public ExecutionNodeRuntimeTests()
    {
        var map = InstrumentationMapFactory.Map(
            projectName: "TestProject",
            statements: [.. Enumerable.Range(0, 8).Select(id => InstrumentationMapFactory.Statement(
                executionNodeEntryStatementId: id < 4 ? EntryA : id < 6 ? EntryB : -1))]);
        _projectState = _repository.Register(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null));
        _runtimeInstance.BindRuntimeState(_projectState);
        ExecutionNodeContext.Current = null;
    }

    public void Dispose() => ExecutionNodeContext.Current = null;

    [Fact]
    public void Enter_ShouldMakeANodeUnderTheCallerNode_AndExitShouldRestoreTheCallerNode()
    {
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);

        // The entry returns the node from before entering (no node is the root)
        var tokenA = orchestrator.EnterExecutionNode(EntryA, _runtimeInstance);
        var nodeA = ExecutionNodeContext.Current!;
        Assert.Same(ExecutionNode.Root, tokenA);
        var tokenB = orchestrator.EnterExecutionNode(EntryB, _runtimeInstance);
        var nodeB = ExecutionNodeContext.Current!;
        Assert.Same(nodeA, tokenB);

        InstrumentationFacade.ExitExecutionNode(tokenB!);
        Assert.Same(nodeA, ExecutionNodeContext.Current);
        // Sibling: created as another node under the same parent
        var tokenSibling = orchestrator.EnterExecutionNode(EntryB, _runtimeInstance);
        var sibling = ExecutionNodeContext.Current!;
        InstrumentationFacade.ExitExecutionNode(tokenSibling!);
        InstrumentationFacade.ExitExecutionNode(tokenA!);
        Assert.Same(ExecutionNode.Root, ExecutionNodeContext.Current);

        var thread = Environment.CurrentManagedThreadId;
        Assert.Equal(
            [(ExecutionNode.Root, EntryA, thread), (nodeA, EntryB, thread), (nodeA, EntryB, thread)],
            new[] { nodeA, nodeB, sibling }.Select(node => (node.Parent, node.EntryStatementId, node.ThreadId)));
        Assert.NotSame(nodeB, sibling);
        Assert.All(new[] { nodeA, nodeB, sibling }, node => Assert.Same(_projectState, node.Project));
        // The number is not assigned until the node is sent
        Assert.All(new[] { nodeA, nodeB, sibling }, node => Assert.Equal(0, node.Id));
    }

    /// <summary>State machine: makes the node on the first entry and remembers it in the field, and switches back to that node on every resume (does not make a new node). The parent stays where it was first run.</summary>
    [Fact]
    public void StateMachine_ShouldMakeItsNodeOnce_AndSwitchBackToItOnEveryResume()
    {
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);
        _projectState.ApplyTracepointSnapshot([0b100001]);
        ExecutionNode? own = null;

        // First time: run inside the caller's node, and it becomes its own node. Leaving at an await returns to the caller
        var caller = orchestrator.EnterExecutionNode(EntryA, _runtimeInstance);
        var callerNode = ExecutionNodeContext.Current!;
        var first = orchestrator.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance);
        Assert.Same(callerNode, first);
        Assert.Same(own, ExecutionNodeContext.Current);
        Assert.Same(callerNode, own!.Parent);
        InstrumentationFacade.ExitExecutionNode(first!);
        InstrumentationFacade.ExitExecutionNode(caller!);

        // Resume: run from a place that is inside no one's node (the scheduler). It switches back to its own node, and hits inside point at that node
        var ownAtFirst = own;
        var resumed = InstrumentationFacade.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance);
        Assert.Same(ExecutionNode.Root, resumed);
        Assert.Same(ownAtFirst, own);
        Assert.Same(own, ExecutionNodeContext.Current);
        orchestrator.RecordTraceValues(5, _runtimeInstance, []);
        InstrumentationFacade.ExitExecutionNode(resumed!);
        Assert.Same(ExecutionNode.Root, ExecutionNodeContext.Current);

        Assert.Same(own, Assert.Single(_traceHitBuffer.DrainAll().Records).ExecutionNode);
    }

    /// <summary>A state machine without a Tracepoint passes through and the field stays empty. When a Tracepoint is placed later, it becomes a node on the next entry.</summary>
    [Fact]
    public void StateMachine_ShouldPassThroughWithoutTracepoint_AndBecomeANodeOnTheNextEntryAfterOneIsPlaced()
    {
        ExecutionNode? own = null;

        Assert.Null(InstrumentationFacade.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance));
        Assert.Null(own);
        Assert.Null(ExecutionNodeContext.Current);

        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);
        _projectState.ApplyTracepointSnapshot([0b100000]);
        var token = orchestrator.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance);
        Assert.Same(ExecutionNode.Root, token);
        Assert.NotNull(own);
        Assert.Same(own, ExecutionNodeContext.Current);
    }

    [Fact]
    public void TraceHit_ShouldCarryTheNodeItWasHitIn()
    {
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);
        _projectState.ApplyTracepointSnapshot([0b100100]);

        orchestrator.RecordTraceValues(2, _runtimeInstance, []);
        var token = orchestrator.EnterExecutionNode(EntryB, _runtimeInstance);
        var node = ExecutionNodeContext.Current;
        orchestrator.RecordTraceValues(5, _runtimeInstance, []);
        InstrumentationFacade.ExitExecutionNode(token!);
        orchestrator.RecordTraceValues(2, _runtimeInstance, []);

        // A hit outside a node has no node (null before passing a wrapper, the root after). A hit inside a node has that node
        Assert.Equal(
            [(2, null), (5, node), (2, ExecutionNode.Root)],
            _traceHitBuffer.DrainAll().Records.Select(hit => (hit.StatementId, hit.ExecutionNode)));
    }

    [Fact]
    [Trait("Spec", "Spec.Observation.NoSelfObservation")]
    public void Enter_ShouldNotMakeANode_WhileObservationIsSuppressed()
    {
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);
        var outer = orchestrator.EnterExecutionNode(EntryA, _runtimeInstance);
        var outerNode = ExecutionNodeContext.Current;

        using (ObservationSuppression.Enter())
        {
            // An instrumented getter called by the evaluation of a value (capture / Inspect) does not appear in the tree
            Assert.Null(orchestrator.EnterExecutionNode(EntryB, _runtimeInstance));
            Assert.Same(outerNode, ExecutionNodeContext.Current);
        }

        InstrumentationFacade.ExitExecutionNode(outer!);
    }

    [Fact]
    public void Enter_ShouldNotThrowIntoUserCode_WhenTheRuntimeIsNotBound()
    {
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);

        Assert.Null(orchestrator.EnterExecutionNode(EntryA, new TestProjectRuntimeInstance()));

        Assert.Null(ExecutionNodeContext.Current);
    }

    /// <summary>A tick carries only the nodes with hits and their ancestors (parents first). Numbers start from 1 in the order they are carried. A node with no hit and no descendant with a hit is not sent.</summary>
    [Fact]
    public void Emit_ShouldSendTheNodesOfHitsWithTheirAncestors_AndNumberThemInSendingOrder()
    {
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);
        var queue = new OutboundMessageQueue();
        var emitter = new RuntimeObservationEmitter(
            _repository, _traceHitBuffer, new StoppedThreadRegistry(), queue, TimeProvider.System, InstrumentationLog.Disabled);
        _projectState.ApplyTracepointSnapshot([0b100000]);

        // A tick with only calls without hits carries no nodes
        InstrumentationFacade.ExitExecutionNode(orchestrator.EnterExecutionNode(EntryA, _runtimeInstance)!);
        emitter.Emit(tickSeq: 4);
        Assert.All(queue.DequeueAll().OfType<ObservationTickMessage>(), sent => Assert.Empty(sent.ExecutionNodes));

        // A (no hit) → B (no hit) and B (2 hits). After that, A without a hit once more
        var tokenA = orchestrator.EnterExecutionNode(EntryA, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(orchestrator.EnterExecutionNode(EntryB, _runtimeInstance)!);
        var tokenB = orchestrator.EnterExecutionNode(EntryB, _runtimeInstance);
        orchestrator.RecordTraceValues(5, _runtimeInstance, []);
        orchestrator.RecordTraceValues(5, _runtimeInstance, []);
        InstrumentationFacade.ExitExecutionNode(tokenB!);
        InstrumentationFacade.ExitExecutionNode(tokenA!);
        InstrumentationFacade.ExitExecutionNode(orchestrator.EnterExecutionNode(EntryA, _runtimeInstance)!);
        orchestrator.RecordTraceValues(5, _runtimeInstance, []);

        emitter.Emit(tickSeq: 5);

        var tick = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        var thread = Environment.CurrentManagedThreadId;
        var build = _projectState.BuildId;
        Assert.Equal(
            [(build, 1L, 0L, EntryA, thread), (build, 2L, 1L, EntryB, thread)],
            tick.ExecutionNodes.Select(node => (node.BuildIdGuid, node.NodeId, node.ParentNodeId, node.EntryStatementId, node.ThreadId)));
        // A hit outside a node is 0
        Assert.Equal([2L, 2L, 0L], tick.TraceEvents.Select(hit => hit.ExecutionNodeId));
        Assert.Empty(tick.SourceLosses);
    }

    /// <summary>The entry mark means "there is a Tracepoint somewhere in the method". It is rebuilt every time the Tracepoint configuration is applied.</summary>
    [Fact]
    public void EntryMarks_ShouldFollowTheTracepointsOfEachMethod()
    {
        var entries = _runtimeInstance.ExecutionNodeEntries!;
        Assert.False(entries.IsEntry(EntryA));

        // Statements 2 (in the middle of method A) and 7 (code that does not become a node)
        _projectState.ApplyTracepointSnapshot([0b10000100]);
        Assert.Equal((true, false, false), (entries.IsEntry(EntryA), entries.IsEntry(2), entries.IsEntry(EntryB)));

        _projectState.ApplyTracepointSnapshot([0b100000]);
        Assert.Equal((false, true), (entries.IsEntry(EntryA), entries.IsEntry(EntryB)));

        _projectState.ApplyTracepointSnapshot([0]);
        Assert.Equal((false, false), (entries.IsEntry(EntryA), entries.IsEntry(EntryB)));
        Assert.Equal((false, false), (entries.IsEntry(-1), entries.IsEntry(8)));
    }
}
