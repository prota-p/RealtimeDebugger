using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;

using WaitEndReason = RealtimeDebugger.Protocol.Messages.WaitEndReason;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

/// <summary>
/// Tick processing puts Execution Nodes into the table of the run: nodes are not in the tick records, and go into one table across projects.
/// Nodes no longer reachable from any hit in the window are discarded at each resend interval, and nodes discarded by the table limit remain as a loss.
/// </summary>
public sealed class ObservationTickProcessorExecutionNodeTests
{
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000003");
    private const long HitTimeMicros = 1_787_968_800_000_000;
    private static readonly Guid BuildA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid BuildB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly long At = DateTimeOffset.Parse("2026-11-15T12:00:00+00:00").ToUnixTimeMilliseconds();

    [Fact]
    public void Nodes_ShouldEnterTheRunTable_AcrossProjects_AndResendShouldNotDuplicate()
    {
        var (processor, process, callback) = Create();
        var first = Tick(5);
        first.ExecutionNodes.Add(Node(BuildB, 7, 0));
        first.ExecutionNodes.Add(Node(BuildA, 8, 7, entryStatementId: 2));
        first.TraceEvents.Add(Hit(BuildA, nodeId: 8));

        // When the tick moves into the next resend interval, the debuggee resends the same node with its ancestors (same number, same contents)
        var resend = Tick(12);
        resend.ExecutionNodes.Add(Node(BuildB, 7, 0));
        resend.ExecutionNodes.Add(Node(BuildA, 8, 7, entryStatementId: 2));

        processor.Process(ClientId, first);
        processor.Process(ClientId, resend);

        // The parent is a node of another project. From the node number of the hit, the parents can be traced across projects
        Assert.Equal(2, process.ExecutionNodes.Count);
        Assert.Equal(
            [new ExecutionNodeEntry(BuildB, 7, 0, 0, 1), new ExecutionNodeEntry(BuildA, 8, 7, 2, 1)],
            process.ExecutionNodes.CollectWithAncestors([8]));

        // The tick update points to the table of the run (nodes are not in per-tick lists). A hit has the node number
        Assert.All(callback.Tables, table => Assert.Same(process.ExecutionNodes, table));
        Assert.Equal(8, Assert.Single(process.GetProject(BuildA)!.CaptureTraceTickHistory(5, 5).Records).Hits()[0].ExecutionNodeId);
        Assert.Empty(callback.Losses);
    }

    /// <summary>Iteration nodes go into the same table with the same numbering as method nodes, and have the iteration number.</summary>
    [Fact]
    public void IterationNodes_ShouldEnterTheSameTable_WithTheirIteration()
    {
        var (processor, process, _) = Create();
        var message = Tick(5);
        message.ExecutionNodes.Add(Node(BuildA, 7, 0));
        var iterationNode = Node(BuildA, 8, 7, entryStatementId: 2);
        iterationNode.Iteration = 3;
        message.ExecutionNodes.Add(iterationNode);
        message.TraceEvents.Add(Hit(BuildA, nodeId: 8));

        processor.Process(ClientId, message);

        Assert.Equal(
            [new ExecutionNodeEntry(BuildA, 7, 0, 0, 1), new ExecutionNodeEntry(BuildA, 8, 7, 2, 1, Iteration: 3)],
            process.ExecutionNodes.CollectWithAncestors([8]));
        Assert.Empty(process.Unrecorded);
    }

    [Fact]
    public void BrokenNodes_ShouldNotEnterTheTable_AndMarkTheRun()
    {
        var (processor, process, _) = Create();
        var message = Tick(5);
        message.ExecutionNodes.Add(Node(BuildA, nodeId: 0, parentNodeId: 0)); // number 0 cannot be distinguished from "outside any node"
        message.ExecutionNodes.Add(Node(BuildA, nodeId: 3, parentNodeId: 0, entryStatementId: 99)); // the entry statement is not in the Map
        var negativeIteration = Node(BuildA, nodeId: 5, parentNodeId: 0);
        negativeIteration.Iteration = -1; // the iteration number is 0 (a method node) or 1 or more
        message.ExecutionNodes.Add(negativeIteration);
        message.ExecutionNodes.Add(Node(BuildA, nodeId: 4, parentNodeId: 0));

        processor.Process(ClientId, message);

        Assert.Equal([4L], process.ExecutionNodes.CollectWithAncestors([3, 4, 5]).Select(node => node.NodeId));
        Assert.Equal(UnrecordedObservationReason.InvalidRecord, Assert.Single(process.Unrecorded).Reason);
    }

    [Fact]
    public void Nodes_ShouldBeKept_WhileTheOldestRetainedRecordIsWithinAPeriodOfThem()
    {
        var (processor, process, _) = Create();

        // Node 1: arrives at tick 5, and the record of a hit pointing to it stays in the window. Node 2: arrives only at tick 5 (no hit record). Node 3: resent at tick 15
        var first = Tick(5);
        first.ExecutionNodes.Add(Node(BuildA, 1, 0));
        first.ExecutionNodes.Add(Node(BuildB, 2, 0));
        first.ExecutionNodes.Add(Node(BuildB, 3, 0));
        first.TraceEvents.Add(Hit(BuildA, nodeId: 1));
        var resend = Tick(15);
        resend.ExecutionNodes.Add(Node(BuildB, 3, 0));

        processor.Process(ClientId, first);
        processor.Process(ClientId, resend);
        processor.Process(ClientId, Tick(26));

        // While the oldest record (tick 5) is in the window, nodes before its resend interval are not discarded either (the hit at tick 5 may point to them)
        Assert.Equal(3, process.ExecutionNodes.Count);
    }

    [Fact]
    public void NodesOlderThanTheWindowByAPeriod_ShouldBeRemoved_WithoutLoss()
    {
        var (processor, process, callback) = Create();

        // A run without any hit record: the head of the window is the current tick. A node that arrived only earlier than one resend interval (10 ticks) before it is not reachable from any hit
        var first = Tick(5);
        first.ExecutionNodes.Add(Node(BuildA, 1, 0));
        first.ExecutionNodes.Add(Node(BuildA, 2, 1));
        var resend = Tick(15);
        resend.ExecutionNodes.Add(Node(BuildA, 2, 1));

        processor.Process(ClientId, first);
        processor.Process(ClientId, resend);
        Assert.Equal(2, process.ExecutionNodes.Count);
        processor.Process(ClientId, Tick(21));

        // Node 1 arrived only at tick 5 (before 21 − 10), so it is discarded. Node 2 arrived at tick 15, so it stays. This is not a loss (no hit points to it any more)
        Assert.Equal([2L], process.ExecutionNodes.CollectWithAncestors([1, 2]).Select(node => node.NodeId));
        Assert.Empty(callback.Losses);
    }

    /// <summary>
    /// The nodes of a held thread are not resent, but they are kept with their ancestors while it is held, and discarded once it is released and the resend interval has passed.
    /// </summary>
    [Fact]
    public void NodesOfHeldThreads_ShouldBeKeptWhileHeld_AndRemovedAfterRelease()
    {
        // The window is 2 ticks, to look at what happens after the record of the stop event has left the window (while it is in the window, that record keeps the node)
        var (processor, process, _) = Create(retention: ObservedProcessBuilder.DefaultFlightRecorderRetention with { RingTicks = 2 });
        var stop = Tick(5);
        stop.ExecutionNodes.Add(Node(BuildA, 1, 0));
        stop.ExecutionNodes.Add(Node(BuildA, 2, 1));
        stop.ExecutionNodes.Add(Node(BuildA, 3, 0));
        stop.TraceEvents.Add(WaitStart(BuildA, nodeId: 2));
        stop.StoppedThreads.Add(Stopped(BuildA, nodeId: 2));

        // While held, the sender puts the whole list into every tick
        processor.Process(ClientId, stop);
        processor.Process(ClientId, WithStopped(Tick(40), nodeId: 2));
        processor.Process(ClientId, WithStopped(Tick(80), nodeId: 2));

        // Node 3 is swept, and node 2 of the held thread and its parent 1 stay
        Assert.Equal([1L, 2L], process.ExecutionNodes.CollectWithAncestors([2, 3]).Select(node => node.NodeId));

        var release = Tick(81);
        release.TraceEvents.Add(WaitEnd(BuildA, nodeId: 2));
        processor.Process(ClientId, release);
        processor.Process(ClientId, Tick(200));
        processor.Process(ClientId, Tick(400));

        Assert.Equal(0, process.ExecutionNodes.Count);
    }

    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public void NodesBeyondTheRunLimit_ShouldBeDroppedOldestFirst_AndRecordedAsLossOfTheirProject()
    {
        var (processor, process, callback) = Create(new DebuggerHostOptions { ExecutionNodeLimitPerRun = 10 });
        var first = Tick(4);
        for (var nodeId = 1; nodeId <= 6; nodeId++)
        {
            first.ExecutionNodes.Add(Node(BuildA, nodeId, 0));
        }

        first.TraceEvents.Add(Hit(BuildA, nodeId: 1));
        var second = Tick(5);
        for (var nodeId = 7; nodeId <= 11; nodeId++)
        {
            second.ExecutionNodes.Add(Node(BuildB, nodeId, 0));
        }

        processor.Process(ClientId, first);
        processor.Process(ClientId, second);

        // When the limit (10) is exceeded, nodes are discarded from the oldest (last arrival tick → number) until 10% is free: nodes 1 and 2. They remain as a loss of the project of the discarded nodes (A), at the tick where they were discarded
        Assert.Equal(9, process.ExecutionNodes.Count);
        Assert.Equal(Enumerable.Range(3, 9).Select(id => (long)id), process.ExecutionNodes.CollectWithAncestors(Enumerable.Range(1, 11).Select(id => (long)id)).Select(node => node.NodeId));
        Assert.Equal(
            ObservationLossEntry.FromDebugger(BuildA, ObservationLossKind.ExecutionNode, ObservationLossReason.ExecutionNodeLimit, 5, count: 2),
            Assert.Single(callback.Losses));

        // Even after the node is discarded, the hit stays and keeps the node number (only the parents cannot be traced)
        Assert.Equal(1, Assert.Single(process.GetProject(BuildA)!.CaptureTraceTickHistory(4, 4).Records).Hits()[0].ExecutionNodeId);
    }

    private static (ObservationTickProcessor Processor, ObservedProcess Process, CapturingCallback Callback) Create(
        DebuggerHostOptions? options = null, FlightRecorderRetention? retention = null)
    {
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder()
            .WithWebSocketClientId(ClientId)
            .WithProject(BuildA, statementCount: 32, projectStableKey: "src/A", flightRecorderRetention: retention)
            .WithProject(BuildB, statementCount: 32, projectStableKey: "src/B", flightRecorderRetention: retention)
            .RegisterTo(repository);
        var processor = ObservationServiceFactory.CreateObservationTickProcessor(repository, options: options);
        var callback = new CapturingCallback();
        processor.SetObservationTickCallback(callback);
        return (processor, process, callback);
    }

    private static ObservationTickMessage Tick(ulong tickSeq)
    {
        var message = new ObservationTickMessage { TickSeq = tickSeq, TimestampUnixMs = At + (long)tickSeq };
        foreach (var buildId in new[] { BuildA, BuildB })
        {
            var snapshot = new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId };
            snapshot.ExecutedBits.Add(0b1);
            message.ExecutionActivitySnapshots.Add(snapshot);
        }

        return message;
    }

    private static ExecutionNode Node(Guid buildId, long nodeId, long parentNodeId, int entryStatementId = 0)
        => new() { BuildIdGuid = buildId, NodeId = nodeId, ParentNodeId = parentNodeId, EntryStatementId = entryStatementId, ThreadId = 1 };

    private static TraceEvent Hit(Guid buildId, long nodeId)
        => new() { TimestampUnixMicros = HitTimeMicros, BuildIdGuid = buildId, StatementId = 0, ExecutionNodeId = nodeId, Hit = new TraceHitBody() };

    private static TraceEvent WaitStart(Guid buildId, long nodeId)
        => new() { TimestampUnixMicros = HitTimeMicros, BuildIdGuid = buildId, StatementId = 0, ThreadId = 1, ExecutionNodeId = nodeId, WaitStart = new WaitStartBody() };

    private static TraceEvent WaitEnd(Guid buildId, long nodeId)
        => new()
        {
            TimestampUnixMicros = HitTimeMicros,
            BuildIdGuid = buildId,
            StatementId = 0,
            ThreadId = 1,
            ExecutionNodeId = nodeId,
            WaitEnd = new WaitEndBody { Reason = WaitEndReason.Resume, WaitedMs = 10 },
        };

    private static StoppedThread Stopped(Guid buildId, long nodeId)
        => new() { BuildIdGuid = buildId, StatementId = 0, ThreadId = 1, ExecutionNodeId = nodeId, SinceUnixMicros = HitTimeMicros, StartSeq = 1 };

    private static ObservationTickMessage WithStopped(ObservationTickMessage message, long nodeId)
    {
        message.StoppedThreads.Add(Stopped(BuildA, nodeId));
        return message;
    }

    private sealed class CapturingCallback : IObservationTickCallback
    {
        public List<ExecutionNodeTable> Tables { get; } = [];
        public List<ObservationLossEntry> Losses { get; } = [];

        public void OnObservationTick(ObservationTickUpdate update)
        {
            Tables.Add(update.ExecutionNodes);
            Losses.AddRange(update.Losses);
        }
    }
}
