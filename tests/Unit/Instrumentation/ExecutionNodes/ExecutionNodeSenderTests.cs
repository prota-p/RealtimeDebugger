using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;
using StoppedThread = RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints.StoppedThread;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ExecutionNodes;

/// <summary>
/// How the nodes to send are chosen: follows the parents from the nodes of the trace events (hits, waits) and carries only the nodes not yet sent in the current resend interval, parents first.
/// When the resend interval changes or the connection is remade, they are carried again with their ancestors under the same numbers. The size limit removes only trace events, never nodes.
/// </summary>
public sealed class ExecutionNodeSenderTests
{
    private const int Thread = 7;

    private readonly ProjectRuntimeState _project;

    public ExecutionNodeSenderTests()
    {
        var map = InstrumentationMapFactory.Map(statements: [.. Enumerable.Range(0, 4).Select(_ => InstrumentationMapFactory.Statement())]);
        _project = new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null);
    }

    [Fact]
    public void Nodes_ShouldBeSentOncePerPeriod_AndOnlyTheUnsentPartOfTheAncestors()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 10);
        var a = Node(ExecutionNode.Root, entry: 0);
        var b = Node(a, entry: 1);
        var c = Node(b, entry: 2);
        var sibling = Node(a, entry: 3);

        // Even when the hit of a deep node comes first, parents are carried first. The second hit in the same tick carries no nodes
        var first = Send(sender, tickSeq: 10, c, c, b);
        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1), (3L, 2L, 2)], Sent(first));
        Assert.Equal([3L, 3L, 2L], first.TraceEvents.Select(hit => hit.ExecutionNodeId));

        // The next tick in the same resend interval: ancestors already sent are not carried, only the new node
        var second = Send(sender, tickSeq: 11, sibling, c);
        Assert.Equal([(4L, 1L, 3)], Sent(second));
        Assert.Equal([4L, 3L], second.TraceEvents.Select(hit => hit.ExecutionNodeId));
    }

    /// <summary>When the resend interval changes, the node a hit points at is carried once more with its ancestors under the same numbers (the receiver recovers the nodes of ticks that did not arrive). A node nothing points at is not carried.</summary>
    [Fact]
    public void Nodes_ShouldBeResentWithTheSameIds_WhenThePeriodChanges()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 10);
        var a = Node(ExecutionNode.Root, entry: 0);
        var b = Node(a, entry: 1);
        var sibling = Node(a, entry: 3);
        Send(sender, tickSeq: 18, b, sibling);
        Assert.Empty(Sent(Send(sender, tickSeq: 19, b)));

        var resent = Send(sender, tickSeq: 20, b);

        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1)], Sent(resent));
        Assert.Equal(2L, Assert.Single(resent.TraceEvents).ExecutionNodeId);
        // Numbers continue from where they were
        Assert.Equal([(4L, 1L, 2)], Sent(Send(sender, tickSeq: 21, Node(a, entry: 2))));
    }

    /// <summary>When the interval is 1 tick, every tick with a hit carries all the ancestors of that hit.</summary>
    [Fact]
    public void Nodes_ShouldCarryAllAncestorsOnEveryTick_WhenTheIntervalIsOneTick()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 1);
        var a = Node(ExecutionNode.Root, entry: 0);
        var b = Node(a, entry: 1);

        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1)], Sent(Send(sender, tickSeq: 1, b)));
        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1)], Sent(Send(sender, tickSeq: 2, b)));
    }

    [Fact]
    public void Nodes_ShouldBeResent_AfterTheConnectionIsRemade()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 1000);
        var a = Node(ExecutionNode.Root, entry: 0);
        Send(sender, tickSeq: 1, a);
        Assert.Empty(Sent(Send(sender, tickSeq: 2, a)));

        sender.ForgetSent();

        Assert.Equal([(1L, 0L, 0)], Sent(Send(sender, tickSeq: 3, a)));
    }

    /// <summary>A hit with no node (null, the root) stays 0. No nodes are carried.</summary>
    [Fact]
    public void HitsOutsideAnyNode_ShouldCarryZero()
    {
        var sender = new ExecutionNodeSender();

        var message = Send(sender, tickSeq: 1, null, ExecutionNode.Root);

        Assert.Empty(message.ExecutionNodes);
        Assert.Equal([0L, 0L], message.TraceEvents.Select(hit => hit.ExecutionNodeId));
    }

    /// <summary>
    /// The size limit of one message removes only trace events. Nodes are not removed, so their numbers do not change, and a node that only a removed hit pointed at also counts as sent
    /// (it is not carried again in the same resend interval).
    /// </summary>
    [Fact]
    public void TrimmedHits_ShouldLeaveTheNodes_AndTheIdsShouldNotChange()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 10);
        var a = Node(ExecutionNode.Root, entry: 0);
        var b = Node(a, entry: 1);
        var c = Node(b, entry: 2);
        var other = Node(ExecutionNode.Root, entry: 3);
        var message = Send(sender, tickSeq: 10, b, c, other, c);

        // A size that exactly fits 1 hit (and all the nodes)
        var dropped = ObservationTickSizeLimiter.TrimTraceEvents(message, ObservationTickSizeLimiter.Measure(message), SizeOf(message, traceEvents: 1), fromTickSeq: 10, toTickSeq: 10);

        Assert.Equal(3, dropped);
        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1), (3L, 2L, 2), (4L, 0L, 3)], Sent(message));
        Assert.Equal(2L, Assert.Single(message.TraceEvents).ExecutionNodeId);
        var loss = Assert.Single(message.SourceLosses);
        Assert.Equal((SourceLossKind.TraceEvent, 3L), (loss.Kind, loss.Count));
        Assert.Equal((3L, 4L), (c.Id, other.Id));

        var next = Send(sender, tickSeq: 11, other, c);
        Assert.Empty(Sent(next));
        Assert.Equal([4L, 3L], next.TraceEvents.Select(hit => hit.ExecutionNodeId));
    }

    /// <summary>Wait events also point at nodes, and are carried in the same sequence as hits in number order (node numbers follow the order in which their first trace event was sent).</summary>
    [Fact]
    public void WaitEvents_ShouldCarryNodeIds_AndBeNumberedInEventOrderWithHits()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 10);
        var early = Node(ExecutionNode.Root, entry: 0);
        var waited = Node(ExecutionNode.Root, entry: 1);
        var late = Node(ExecutionNode.Root, entry: 2);

        var message = Send(
            sender,
            tickSeq: 10,
            [Event(Hit(early, at: 10)), WaitStart(waited, at: 20), WaitEnd(waited, at: 25), Event(Hit(late, at: 30))]);

        Assert.Equal([(1L, 0L, 0), (2L, 0L, 1), (3L, 0L, 2)], Sent(message));
        Assert.Equal([1L, 2L, 2L, 3L], message.TraceEvents.Select(traceEvent => traceEvent.ExecutionNodeId));
    }

    /// <summary>Even when all trace events are removed, the nodes that held threads point at remain, and their numbers do not change.</summary>
    [Fact]
    public void StoppedThreads_ShouldKeepTheirNodes_WhenEventsAreTrimmed()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 10);
        var a = Node(ExecutionNode.Root, entry: 0);
        var b = Node(a, entry: 1);
        var message = Send(sender, tickSeq: 10, [WaitStart(b, at: 20)], [Stopped(b)]);

        var dropped = ObservationTickSizeLimiter.TrimTraceEvents(message, ObservationTickSizeLimiter.Measure(message), SizeOf(message, traceEvents: 0), fromTickSeq: 10, toTickSeq: 10);

        Assert.Equal(1, dropped);
        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1)], Sent(message));
        Assert.Equal(2L, Assert.Single(message.StoppedThreads).ExecutionNodeId);
    }

    /// <summary>Even a tick without trace events carries the nodes of held threads. When the resend interval changes, they are carried again with their ancestors under the same numbers (the start and the held list have the same number).</summary>
    [Fact]
    public void StoppedThreads_ShouldSendAndResendNodes_OnTicksWithoutEvents()
    {
        var sender = new ExecutionNodeSender(resendIntervalTicks: 10);
        var a = Node(ExecutionNode.Root, entry: 0);
        var b = Node(a, entry: 1);

        var start = Send(sender, tickSeq: 10, [WaitStart(b, at: 1)], [Stopped(b)]);
        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1)], Sent(start));
        Assert.Equal(2L, Assert.Single(start.TraceEvents).ExecutionNodeId);

        var later = Send(sender, tickSeq: 20, [], [Stopped(b)]);
        Assert.Equal([(1L, 0L, 0), (2L, 1L, 1)], Sent(later));
        Assert.Equal(2L, Assert.Single(later.StoppedThreads).ExecutionNodeId);
    }

    /// <summary>Waits and held threads with no node (null, the root) stay 0.</summary>
    [Fact]
    public void WaitEventsOutsideAnyNode_ShouldCarryZero()
    {
        var message = Send(
            new ExecutionNodeSender(),
            tickSeq: 1,
            [WaitStart(null, at: 0), WaitEnd(ExecutionNode.Root, at: 5)],
            [Stopped(null)]);

        Assert.Empty(message.ExecutionNodes);
        Assert.Equal([0L, 0L], message.TraceEvents.Select(traceEvent => traceEvent.ExecutionNodeId));
        Assert.Equal(0L, Assert.Single(message.StoppedThreads).ExecutionNodeId);
    }

    private ExecutionNode Node(ExecutionNode parent, int entry) => new(parent, _project, entry, Thread);

    private TraceHitRecord Hit(ExecutionNode? node, long at = 0) => new TraceHitRecord(_project.BuildId, 1, Thread, at, []).WithExecutionNode(node);

    private static TraceEventRecord Event(in TraceHitRecord hit) => TraceEventRecord.Hit(hit);

    private TraceEventRecord WaitStart(ExecutionNode? node, long at)
        => TraceEventRecord.WaitStart(_project.BuildId, 1, Thread, at, Timeout.Infinite, node);

    private TraceEventRecord WaitEnd(ExecutionNode? node, long at)
        => TraceEventRecord.WaitEnd(_project.BuildId, 1, Thread, at, WaitEndCause.Resume, waitedMilliseconds: 5, limitMilliseconds: Timeout.Infinite, node);

    private StoppedThread Stopped(ExecutionNode? node)
        => new(_project.BuildId, 1, Thread, monotonicSince: 0, Timeout.Infinite, startSeq: 1, node);

    private ObservationTickMessage Send(ExecutionNodeSender sender, ulong tickSeq, params ExecutionNode?[] nodesOfHits)
        => Send(sender, tickSeq, [.. nodesOfHits.Select(node => Event(Hit(node)))]);

    private static ObservationTickMessage Send(ExecutionNodeSender sender, ulong tickSeq, List<TraceEventRecord> traceEvents, List<StoppedThread>? stoppedThreads = null)
    {
        var message = ObservationTickMessageConverter.Convert(
            tickSeq,
            DateTimeOffset.UnixEpoch,
            default,
            [],
            traceEvents,
            stoppedThreads ?? [],
            new SourceLossWindow(new Dictionary<Guid, DroppedTraceEvents>(), new Dictionary<Guid, long>(), tickSeq, tickSeq));
        sender.AppendNodesOf(tickSeq, traceEvents, stoppedThreads ?? [], message);
        return message;
    }

    private static IEnumerable<(long NodeId, long ParentNodeId, int Entry)> Sent(ObservationTickMessage message)
        => message.ExecutionNodes.Select(node => (node.NodeId, node.ParentNodeId, node.EntryStatementId));

    private static int SizeOf(ObservationTickMessage message, int traceEvents)
    {
        var kept = message.Clone();
        while (kept.TraceEvents.Count > traceEvents)
        {
            kept.TraceEvents.RemoveAt(kept.TraceEvents.Count - 1);
        }

        return kept.CalculateSize();
    }
}
