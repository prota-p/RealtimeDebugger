using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.TraceEvents;

/// <summary>
/// The single queue of trace events: the number assigned on append matches the append order and the order of the drained queue. Trace events discarded by the limit also take a number,
/// and the discarding is reported as a count and the first number per project.
/// </summary>
public sealed class TraceEventBufferTests
{
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000002");
    private static readonly Guid OtherBuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000003");

    /// <summary>Numbers are assigned from 1 in append order and continue across drains (a serial number within the run). Hits and waits line up in the same queue.</summary>
    [Fact]
    public void Append_ShouldNumberEventsInAppendOrder_AcrossKindsAndDrains()
    {
        var buffer = new TraceEventBuffer();

        Assert.Equal(1UL, buffer.Append(Hit(BuildId, threadId: 1)));
        Assert.Equal(2UL, buffer.Append(TraceEventRecord.WaitStart(BuildId, 3, threadId: 2, 0, Timeout.Infinite, null)));
        var first = buffer.DrainAll().Records;
        Assert.Equal(3UL, buffer.Append(TraceEventRecord.WaitEnd(BuildId, 3, threadId: 2, 0, WaitEndCause.Resume, 5, Timeout.Infinite, null)));
        var second = buffer.DrainAll().Records;

        Assert.Equal([(1UL, TraceEventKind.Hit), (2UL, TraceEventKind.WaitStart)], first.Select(record => (record.Seq, record.Kind)));
        Assert.Equal([(3UL, TraceEventKind.WaitEnd)], second.Select(record => (record.Seq, record.Kind)));
    }

    /// <summary>Trace events beyond the limit are discarded regardless of kind, and the count and the first number are kept per project. A drain resets the counts, and the numbers continue.</summary>
    [Fact]
    public void Append_ShouldDropBeyondCapacity_AndReportCountAndFirstSeqPerProject()
    {
        var buffer = new TraceEventBuffer(capacity: 2);

        buffer.Append(Hit(BuildId, threadId: 1));
        buffer.Append(Hit(BuildId, threadId: 1));
        Assert.Equal(3UL, buffer.Append(TraceEventRecord.WaitStart(BuildId, 3, threadId: 1, 0, 100, null)));
        buffer.Append(Hit(OtherBuildId, threadId: 2));
        buffer.Append(TraceEventRecord.WaitEnd(BuildId, 3, threadId: 1, 0, WaitEndCause.Elapsed, 100, 100, null));

        var drained = buffer.DrainAll();

        Assert.Equal([1UL, 2UL], drained.Records.Select(record => record.Seq));
        Assert.Equal((2L, 3UL), (drained.DroppedByProject[BuildId].Count, drained.DroppedByProject[BuildId].FirstSeq));
        Assert.Equal((1L, 4UL), (drained.DroppedByProject[OtherBuildId].Count, drained.DroppedByProject[OtherBuildId].FirstSeq));
        Assert.Equal(3L, drained.TotalDroppedCount);

        buffer.Append(Hit(BuildId, threadId: 1));
        var next = buffer.DrainAll();
        Assert.Equal([6UL], next.Records.Select(record => record.Seq));
        Assert.Empty(next.DroppedByProject);
    }

    /// <summary>Even with concurrent appends the numbers have no duplicates or gaps, and the drained queues joined together stay in number order (missed events are checked more strictly than "the totals match").</summary>
    [Fact]
    public async Task Append_ShouldKeepSeqOrderWithoutGaps_WhenDrainsInterleaveWithConcurrentAppends()
    {
        const int Threads = 8;
        const int EventsPerThread = 600;

        var cancellationToken = TestContext.Current.CancellationToken;
        var buffer = new TraceEventBuffer(capacity: Threads * EventsPerThread);
        var drained = new List<TraceEventRecord>();
        using var appendersDone = new CountdownEvent(Threads);

        // The drain side (equivalent to the tick loop). A drain swaps the held list, so missed events cannot be detected unless the two interleave.
        var drainLoop = Task.Run(
            () =>
            {
                while (!appendersDone.IsSet)
                {
                    drained.AddRange(buffer.DrainAll().Records);
                    Thread.Yield();
                }

                drained.AddRange(buffer.DrainAll().Records);
            },
            cancellationToken);

        var appenders = Enumerable.Range(0, Threads).Select(threadIndex => Task.Run(
            () =>
            {
                for (var i = 0; i < EventsPerThread; i++)
                {
                    buffer.Append(Hit(BuildId, threadIndex));
                }

                appendersDone.Signal();
            },
            cancellationToken)).ToArray();

        await Task.WhenAll(appenders).WaitAsync(UnitTimeouts.Hang, cancellationToken);
        await drainLoop.WaitAsync(UnitTimeouts.Hang, cancellationToken);

        Assert.Equal(
            Enumerable.Range(1, Threads * EventsPerThread).Select(seq => (ulong)seq),
            drained.Select(record => record.Seq));
    }

    private static TraceEventRecord Hit(Guid buildId, int threadId)
        => TraceEventRecord.Hit(new TraceHitRecord(buildId, statementId: 1, threadId, monotonicTimestamp: 0, []));
}
