using System.Diagnostics;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;

namespace RealtimeDebugger.Tests.Benchmarks.Instrumentation;

/// <summary>
/// Measures the amount and time of the send thread putting nodes in a tick: material for deciding the length of the resend interval (<see cref="RealtimeDebugger.Protocol.Messages.ExecutionNode.ResendIntervalTicks"/>).
/// The length changes only nodes that live across ticks (ancestors of deep calls, coroutines); a node that starts and ends within one tick is carried once whatever the length.
/// </summary>
/// <remarks>Results are written to `%TEMP%/rtdg-execution-node-send.txt`. The only judgment is the order-of-magnitude guard. Always run it in Release.</remarks>
public sealed class ExecutionNodeSendBenchmarks
{
    private const string ResultFileName = "rtdg-execution-node-send.txt";
    private const int Ticks = 100;

    private readonly ProjectRuntimeState _project;

    public ExecutionNodeSendBenchmarks()
    {
        var map = InstrumentationMapFactory.Map(statements: [.. Enumerable.Range(0, 4).Select(_ => InstrumentationMapFactory.Statement())]);
        _project = new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null);
    }

    [Fact(Explicit = true)]
    public void SendingNodes_ShouldBeMeasuredAcrossResendIntervals()
    {
        var worst = 0.0;
        foreach (var interval in new ulong[] { 1, 10, 100 })
        {
            // Calls that start and end within one tick: under common ancestors of depth 10, one hit each on 4,096 new nodes every tick
            var mainLoop = Chain(ExecutionNode.Root, depth: 10);
            worst = Math.Max(worst, Measure("short calls (4,096 new nodes per tick under 10 ancestors)", interval, _ =>
                [.. Enumerable.Range(0, 4096).Select(_ => Hit(Node(mainLoop)))]));

            // Coroutines: 1,000 long-lived nodes hit once each every tick
            var coroutines = Enumerable.Range(0, 1000).Select(_ => Node(mainLoop)).ToArray();
            worst = Math.Max(worst, Measure("coroutines (1,000 long-lived nodes, one hit each per tick)", interval, _ => [.. coroutines.Select(Hit)]));

            // Deep recursion: one hit every tick at the bottom, at depth 10,000
            var bottom = Chain(ExecutionNode.Root, depth: 10_000);
            worst = Math.Max(worst, Measure("deep recursion (one hit per tick at depth 10,000)", interval, _ => [Hit(bottom)]));

            // Long loop: 4,096 iterations every tick in one method node, one hit per iteration (as many iteration nodes as iterations are made; iteration numbers keep growing throughout the run)
            var looping = Node(mainLoop);
            long iteration = 1_000_000;
            worst = Math.Max(worst, Measure("long loop (4,096 iterations per tick, one hit each, under one method node)", interval, _ =>
                [.. Enumerable.Range(0, 4096).Select(_ => Hit(Iteration(looping, ++iteration)))]));

            // Nested loops: 64 outer iterations × 64 inner iterations, one hit per inner iteration (64 outer iteration nodes are also made)
            long outer = 0;
            worst = Math.Max(worst, Measure("nested loop (64 x 64 iterations per tick, one hit per inner iteration)", interval, _ =>
                [.. Enumerable.Range(0, 64).SelectMany(_ =>
                {
                    var outerNode = Iteration(looping, ++outer);
                    return Enumerable.Range(1, 64).Select(inner => Hit(Iteration(outerNode, inner)));
                })]));
        }

#if !DEBUG
        // Order-of-magnitude guard: 1/5 of the tick period (100 ms). The measured worst (2026-12-05, Release, VM) is 3.7 ms, for deep recursion with length 1
        Assert.True(worst < 20_000.0, $"Appending execution nodes took {worst:F0} us per tick (guard: 20,000 us).");
#endif
    }

    /// <summary>Puts nodes in for 100 ticks, and outputs the number of nodes, the bytes of nodes, and the time per tick (only the processing that puts nodes in).</summary>
    private double Measure(string scenario, ulong interval, Func<int, List<TraceHitRecord>> hitsOfTick)
    {
        var sender = new ExecutionNodeSender(interval);
        var noDropped = new Dictionary<Guid, DroppedTraceEvents>();
        var noInternal = new Dictionary<Guid, long>();
        long nodes = 0;
        long bytes = 0;
        var elapsed = TimeSpan.Zero;
        for (var tick = 0; tick < Ticks; tick++)
        {
            var tickSeq = (ulong)(tick + 1000);
            List<TraceEventRecord> hits = [.. hitsOfTick(tick).Select(hit => TraceEventRecord.Hit(hit))];
            var message = ObservationTickMessageConverter.Convert(
                tickSeq, DateTimeOffset.UnixEpoch, default, [], hits, [], new SourceLossWindow(noDropped, noInternal, tickSeq, tickSeq));
            var withoutNodes = message.CalculateSize();
            var stopwatch = Stopwatch.StartNew();
            sender.AppendNodesOf(tickSeq, hits, [], message);
            stopwatch.Stop();
            elapsed += stopwatch.Elapsed;
            nodes += message.ExecutionNodes.Count;
            bytes += message.CalculateSize() - withoutNodes;
        }

        var microsPerTick = elapsed.TotalMilliseconds * 1000.0 / Ticks;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} ExecutionNode send [{scenario}] interval {interval}: " +
            $"{(double)nodes / Ticks:F0} nodes/tick, {(double)bytes / Ticks / 1024.0:F1} KB/tick, {microsPerTick:F0} us/tick";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), ResultFileName), line + Environment.NewLine);
        Console.WriteLine(line);
        return microsPerTick;
    }

    private ExecutionNode Chain(ExecutionNode from, int depth)
    {
        var node = from;
        for (var i = 0; i < depth; i++)
        {
            node = Node(node);
        }

        return node;
    }

    private ExecutionNode Node(ExecutionNode parent) => new(parent, _project, entryStatementId: 1, threadId: 7);

    private ExecutionNode Iteration(ExecutionNode parent, long iteration) => new(parent, _project, entryStatementId: 2, threadId: 7, iteration);

    private TraceHitRecord Hit(ExecutionNode node) => new TraceHitRecord(_project.BuildId, 1, 7, 0, []).WithExecutionNode(node);
}
