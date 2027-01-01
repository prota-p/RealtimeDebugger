using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application;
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

/// <summary>
/// One loop iteration: the method node only counts iterations, and an iteration node is made only for an iteration with a hit. Hits in the same iteration point at the same iteration node,
/// and the parent of an iteration node is the iteration node of the outer loop (the method node if there is none). The parent of the node of a method called from inside a loop is the caller's current iteration node.
/// </summary>
/// <remarks>The current node is per-thread state, so each test returns to no node at the end.</remarks>
public sealed class LoopIterationRuntimeTests : IDisposable
{
    // Method A (entry 0): 1 = head statement of the outer loop, 2 = outer body, 3 = head statement of the inner loop, 4 = inner body, 5 = after the loops.
    // Method B (entry 6): 7 = head statement of the loop, 8 = body. 9 is code that does not become a node.
    private const int EntryA = 0;
    private const int OuterHead = 1;
    private const int OuterBody = 2;
    private const int InnerHead = 3;
    private const int InnerBody = 4;
    private const int AfterLoops = 5;
    private const int EntryB = 6;
    private const int HeadB = 7;
    private const int BodyB = 8;

    private const int OuterSlot = 0;
    private const int InnerSlot = 1;
    private const int LoopCountA = 2;

    private readonly ProjectRuntimeRepository _repository = new();
    private readonly TraceEventBuffer _traceHitBuffer = new();
    private readonly ProjectRuntimeState _projectState;
    private readonly TestProjectRuntimeInstance _runtimeInstance = new();
    private readonly DebuggeeRuntimeOrchestrator _orchestrator;

    public LoopIterationRuntimeTests()
    {
        int[] loopOfStatement = [-1, 0, 0, 1, 1, -1, -1, 2, 2, -1];
        var map = InstrumentationMapFactory.Map(
            projectName: "TestProject",
            statements: [.. loopOfStatement.Select((loopId, id) => InstrumentationMapFactory.Statement(
                executionNodeEntryStatementId: id < EntryB ? EntryA : id < 9 ? EntryB : -1,
                loopId: loopId))],
            loops: [InstrumentationMapFactory.Loop(OuterHead), InstrumentationMapFactory.Loop(InnerHead, 0), InstrumentationMapFactory.Loop(HeadB)]);
        _projectState = _repository.Register(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null));
        _runtimeInstance.BindRuntimeState(_projectState);
        _projectState.ApplyTracepointSnapshot([0b11_1111_1111]);
        _orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(_repository, _traceHitBuffer);
        ExecutionNodeContext.Current = null;
    }

    public void Dispose() => ExecutionNodeContext.Current = null;

    [Fact]
    public void HitsInOneIteration_ShouldShareOneIterationNode_AndTheNextIterationShouldGetANewOne()
    {
        var method = EnterA();

        AdvanceOuter(method);
        Hit(OuterHead);
        Hit(OuterBody);
        AdvanceOuter(method);
        Hit(OuterBody);

        var nodes = HitNodes();
        Assert.Same(nodes[0], nodes[1]);
        Assert.NotSame(nodes[0], nodes[2]);
        // Iteration node: the parent is the method node, the entry statement is the head statement of the loop, and iteration numbers start from 1
        Assert.Equal(
            [(method, OuterHead, 1L), (method, OuterHead, 2L)],
            new[] { nodes[0], nodes[2] }.Select(node => (node.Parent, node.EntryStatementId, node.Iteration)));
        Assert.All(nodes, node => Assert.Same(_projectState, node.Project));
        // The method node is not an iteration node
        Assert.Equal(0, method.Iteration);
    }

    /// <summary>An iteration without a hit makes no node (it is only counted). A hit in a later iteration has the number of that iteration.</summary>
    [Fact]
    public void IterationsWithoutHits_ShouldOnlyBeCounted()
    {
        var method = EnterA();

        AdvanceOuter(method);
        AdvanceOuter(method);
        Assert.Null(method.Loops![OuterSlot].Node);
        AdvanceOuter(method);
        Hit(OuterBody);

        Assert.Equal(3, Assert.Single(HitNodes()).Iteration);
    }

    /// <summary>The iteration node of the inner loop is a child of the outer iteration node. When the outer loop advances to the next iteration, the inner one counts again from 1.</summary>
    [Fact]
    public void InnerIterationNode_ShouldHangUnderTheOuterIterationNode_AndRestartWhenTheOuterAdvances()
    {
        var method = EnterA();

        AdvanceOuter(method);
        AdvanceInner(method);
        AdvanceInner(method);
        Hit(InnerBody);
        Hit(OuterBody);
        AdvanceOuter(method);
        AdvanceInner(method);
        Hit(InnerBody);

        var nodes = HitNodes();
        Assert.Equal(
            [(InnerHead, 2L), (OuterHead, 1L), (InnerHead, 1L)],
            nodes.Select(node => (node.EntryStatementId, node.Iteration)));
        // Even when the inner hit comes first, there is one outer iteration node (the parent of the inner iteration node and the node of the hit in the outer body are the same)
        Assert.Same(nodes[1], nodes[0].Parent);
        Assert.Equal((OuterHead, 2L, method), (nodes[2].Parent.EntryStatementId, nodes[2].Parent.Iteration, nodes[2].Parent.Parent));
    }

    /// <summary>A hit on a statement outside the loops has the method node. A hit inside a loop whose head statement has not been passed yet attaches to the outer side (the outer iteration node or the method node).</summary>
    [Fact]
    public void Hits_ShouldAttachToTheOuterNode_WhenTheLoopHeadHasNotBeenPassed()
    {
        var method = EnterA();

        Hit(AfterLoops);
        Hit(InnerBody);
        AdvanceOuter(method);
        Hit(InnerBody);

        var nodes = HitNodes();
        Assert.Same(method, nodes[0]);
        Assert.Same(method, nodes[1]);
        Assert.Equal((method, OuterHead, 1L), (nodes[2].Parent, nodes[2].EntryStatementId, nodes[2].Iteration));
    }

    /// <summary>
    /// When the current node is the node of another method (a hit inside a call that was already running before the Tracepoint was placed), the iterations of that node are not read.
    /// If they were read, a loop iteration of the caller would appear as a loop iteration of the callee.
    /// </summary>
    [Fact]
    public void Hits_ShouldStayOnTheCurrentNode_WhenItBelongsToAnotherMethod()
    {
        var method = EnterA();
        AdvanceOuter(method);

        Hit(BodyB);

        Assert.Same(method, Assert.Single(HitNodes()));
    }

    /// <summary>A hit in a method called from inside a loop points at the callee's node and the iteration of the loop inside it.</summary>
    [Fact]
    public void CalleeHits_ShouldUseTheLoopsOfTheCallee()
    {
        var method = EnterA();
        AdvanceOuter(method);
        var token = _orchestrator.EnterExecutionNode(EntryB, _runtimeInstance);
        var callee = ExecutionNodeContext.Current!;

        callee.AdvanceLoop(slot: 0, loopCount: 1, descendantCount: 0);
        Hit(BodyB);
        InstrumentationFacade.ExitExecutionNode(token!);

        var node = Assert.Single(HitNodes());
        Assert.Equal((callee, HeadB, 1L), (node.Parent, node.EntryStatementId, node.Iteration));
        Assert.Same(method, callee.Parent);
    }

    /// <summary>
    /// The parent of the node of a method called from inside a loop is the caller's current iteration node (made even without a hit). Hits in that iteration also point at the same node.
    /// The exit returns to the current node from before entering (the method node). It is the same with a method without a node in between, because the current node stays the caller's.
    /// </summary>
    [Fact]
    public void ChildNode_ShouldHangUnderTheCurrentIterationNodeOfTheCaller()
    {
        var method = EnterA();
        AdvanceOuter(method);
        AdvanceOuter(method);
        method.SetCurrentLoop(0);

        var callee = EnterB(out var token);
        InstrumentationFacade.ExitExecutionNode(token);
        Hit(OuterBody);

        Assert.Equal((method, OuterHead, 2L), (callee.Parent.Parent, callee.Parent.EntryStatementId, callee.Parent.Iteration));
        Assert.Same(callee.Parent, Assert.Single(HitNodes()));
        Assert.Same(method, token);
        Assert.Same(method, ExecutionNodeContext.Current);
    }

    /// <summary>The parent is the iteration node of the loop that directly encloses the calling statement. After leaving the inner loop it is the outer iteration node, and outside the loops it is the method node.</summary>
    [Fact]
    public void ChildNode_ShouldFollowTheLoopOfTheCallingStatement()
    {
        var method = EnterA();
        AdvanceOuter(method);
        AdvanceInner(method);

        method.SetCurrentLoop(1);
        var fromInner = EnterB(out var token);
        InstrumentationFacade.ExitExecutionNode(token);
        method.SetCurrentLoop(0);
        var fromOuter = EnterB(out token);
        InstrumentationFacade.ExitExecutionNode(token);
        method.SetCurrentLoop(-1);
        var fromOutside = EnterB(out token);
        InstrumentationFacade.ExitExecutionNode(token);

        Assert.Equal((InnerHead, 1L), (fromInner.Parent.EntryStatementId, fromInner.Parent.Iteration));
        Assert.Same(fromInner.Parent.Parent, fromOuter.Parent);
        Assert.Equal((method, OuterHead, 1L), (fromOuter.Parent.Parent, fromOuter.Parent.EntryStatementId, fromOuter.Parent.Iteration));
        Assert.Same(method, fromOutside.Parent);
    }

    /// <summary>When called from inside a loop whose head statement has not been passed yet, the outer side (the outer iteration node or the method node) is the parent. An unknown loop number is treated as outside the loops.</summary>
    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 1, true)]
    [InlineData(true, 99, false)]
    public void ChildNode_ShouldHangUnderTheOuterNode_WhenTheLoopHeadHasNotBeenPassed(bool outerPassed, int currentLoop, bool underOuterIteration)
    {
        var method = EnterA();
        if (outerPassed)
        {
            AdvanceOuter(method);
        }

        method.SetCurrentLoop(currentLoop);
        var callee = EnterB(out _);

        if (underOuterIteration)
        {
            Assert.Equal((method, OuterHead, 1L), (callee.Parent.Parent, callee.Parent.EntryStatementId, callee.Parent.Iteration));
        }
        else
        {
            Assert.Same(method, callee.Parent);
        }
    }

    /// <summary>The parent of the node of a state machine created inside a loop is the iteration node at that time. Even when it resumes after the caller has advanced to the next iteration, the parent stays the same.</summary>
    [Fact]
    public void StateMachineNode_ShouldKeepTheIterationNodeItWasCreatedUnder()
    {
        var method = EnterA();
        AdvanceOuter(method);
        method.SetCurrentLoop(0);
        ExecutionNode? own = null;
        var first = _orchestrator.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(first!);
        var parent = own!.Parent;

        AdvanceOuter(method);
        var resumed = InstrumentationFacade.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(resumed!);

        Assert.Equal((method, 1L), (parent.Parent, parent.Iteration));
        Assert.Same(parent, own.Parent);
        Assert.Same(method, resumed);
    }

    /// <summary>
    /// The node of an iterator created in the head statement of a loop has the outside of that loop as its parent (the head statement advances the same iterator on every iteration, so it is not made a child of the first iteration).
    /// For the head statement of the outer loop it is the method node, and for the head statement of the inner loop it is the current outer iteration node.
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void IteratorNode_ShouldHangOutsideTheLoop_WhenCreatedInTheLoopHead(int headOfLoop, bool underOuterIteration)
    {
        var method = EnterA();
        AdvanceOuter(method);
        AdvanceInner(method);
        method.SetCurrentLoopAtHead(headOfLoop);
        ExecutionNode? own = null;

        var token = _orchestrator.EnterExecutionNodeOfIterator(ref own, EntryB, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(token!);
        AdvanceOuter(method);
        var resumed = InstrumentationFacade.EnterExecutionNodeOfIterator(ref own, EntryB, _runtimeInstance);

        if (underOuterIteration)
        {
            Assert.Equal((method, OuterHead, 1L), (own!.Parent.Parent, own.Parent.EntryStatementId, own.Parent.Iteration));
        }
        else
        {
            Assert.Same(method, own!.Parent);
        }

        Assert.Same(method, token);
        Assert.Same(method, resumed);
        Assert.Same(own, ExecutionNodeContext.Current);
    }

    /// <summary>It attaches to the outside only when it is both "the head statement" and "an iterator". The node of an iterator created in a body statement, and the node of an ordinary or async method called from the head statement, have that iteration node as the parent.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ChildNode_ShouldHangUnderTheIteration_UnlessItIsAnIteratorCreatedInTheLoopHead(bool atHead, bool iterator)
    {
        var method = EnterA();
        AdvanceOuter(method);
        AdvanceOuter(method);
        if (atHead)
        {
            method.SetCurrentLoopAtHead(0);
        }
        else
        {
            method.SetCurrentLoop(0);
        }

        ExecutionNode? own = null;
        var token = iterator
            ? _orchestrator.EnterExecutionNodeOfIterator(ref own, EntryB, _runtimeInstance)
            : _orchestrator.EnterExecutionNodeOfStateMachine(ref own, EntryB, _runtimeInstance);
        InstrumentationFacade.ExitExecutionNode(token!);
        var plain = EnterB(out _);

        Assert.Equal((method, OuterHead, 2L), (own!.Parent.Parent, own.Parent.EntryStatementId, own.Parent.Iteration));
        Assert.Same(own.Parent, plain.Parent);
    }

    /// <summary>Even when the head statement mark is an unknown loop number, it does not throw and is treated as outside the loops.</summary>
    [Fact]
    public void IteratorNode_ShouldHangUnderTheMethodNode_WhenTheHeadMarkNamesAnUnknownLoop()
    {
        var method = EnterA();
        AdvanceOuter(method);
        method.SetCurrentLoopAtHead(99);
        ExecutionNode? own = null;

        _orchestrator.EnterExecutionNodeOfIterator(ref own, EntryB, _runtimeInstance);

        Assert.Same(method, own!.Parent);
    }

    /// <summary>
    /// State machine: the iteration notes are in the node (a field of the state machine), so it stays in the same iteration after leaving at an await and resuming. A hit after the resume points at the same iteration node as a hit before the await.
    /// A state machine that became a node partway has no iteration node until it next passes the head statement (hits attach to the state machine's node).
    /// </summary>
    [Fact]
    public void StateMachine_ShouldKeepTheIterationAcrossResumes_AndCountFromTheFirstHeadPassAfterItBecameANode()
    {
        ExecutionNode? own = null;

        // Right after becoming a node (a Tracepoint was placed in the middle of the loop): the head statement has not been passed yet
        var first = _orchestrator.EnterExecutionNodeOfStateMachine(ref own, EntryA, _runtimeInstance);
        Hit(OuterBody);
        AdvanceOuter(own!);
        Hit(OuterBody);
        InstrumentationFacade.ExitExecutionNode(first!);

        // Resume (does not pass the head statement)
        var resumed = InstrumentationFacade.EnterExecutionNodeOfStateMachine(ref own, EntryA, _runtimeInstance);
        Hit(OuterBody);
        AdvanceOuter(own!);
        Hit(OuterBody);
        InstrumentationFacade.ExitExecutionNode(resumed!);

        var nodes = HitNodes();
        Assert.Same(own, nodes[0]);
        Assert.Equal((own, OuterHead, 1L), (nodes[1].Parent, nodes[1].EntryStatementId, nodes[1].Iteration));
        Assert.Same(nodes[1], nodes[2]);
        Assert.Equal((own, 2L), (nodes[3].Parent, nodes[3].Iteration));
    }

    /// <summary>The call that advances the iteration is made from inside user code. Even a number that points outside the slots does not throw and is not counted.</summary>
    [Theory]
    [InlineData(2, 0)]
    [InlineData(-1, 0)]
    [InlineData(1, 1)]
    public void AdvanceLoop_ShouldDoNothing_WhenTheSlotIsOutOfRange(int slot, int descendantCount)
    {
        var method = EnterA();

        method.AdvanceLoop(slot, LoopCountA, descendantCount);

        // The last slot (the current loop) is not touched either
        Assert.All(method.Loops!, loop => Assert.Equal(0, loop.Iteration));
    }

    /// <summary>A tick carries the iteration node a hit points at together with its ancestors (the outer iteration node, the method node). An iteration node has its iteration number, and a method node has 0.</summary>
    [Fact]
    public void Emit_ShouldSendIterationNodesWithTheirIterations()
    {
        var queue = new OutboundMessageQueue();
        var emitter = new RuntimeObservationEmitter(
            _repository, _traceHitBuffer, new StoppedThreadRegistry(), queue, TimeProvider.System, InstrumentationLog.Disabled);
        var method = EnterA();
        AdvanceOuter(method);
        AdvanceOuter(method);
        AdvanceInner(method);
        Hit(InnerBody);
        Hit(AfterLoops);

        emitter.Emit(tickSeq: 1);

        var tick = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        Assert.Equal(
            [(1L, 0L, EntryA, 0L), (2L, 1L, OuterHead, 2L), (3L, 2L, InnerHead, 1L)],
            tick.ExecutionNodes.Select(node => (node.NodeId, node.ParentNodeId, node.EntryStatementId, node.Iteration)));
        Assert.Equal([3L, 1L], tick.TraceEvents.Select(hit => hit.ExecutionNodeId));
    }

    private ExecutionNode EnterA()
    {
        _orchestrator.EnterExecutionNode(EntryA, _runtimeInstance);
        return ExecutionNodeContext.Current!;
    }

    private ExecutionNode EnterB(out ExecutionNode token)
    {
        token = _orchestrator.EnterExecutionNode(EntryB, _runtimeInstance)!;
        return ExecutionNodeContext.Current!;
    }

    private static void AdvanceOuter(ExecutionNode method) => method.AdvanceLoop(OuterSlot, LoopCountA, descendantCount: 1);

    private static void AdvanceInner(ExecutionNode method) => method.AdvanceLoop(InnerSlot, LoopCountA, descendantCount: 0);

    private void Hit(int statementId) => _orchestrator.RecordTraceValues(statementId, _runtimeInstance, []);

    private List<ExecutionNode> HitNodes() => [.. _traceHitBuffer.DrainAll().Records.Select(hit => hit.ExecutionNode!)];
}
