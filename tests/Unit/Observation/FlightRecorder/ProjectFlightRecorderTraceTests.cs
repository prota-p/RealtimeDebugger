using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>Unit tests of Layer 2 (Trace Tick Record) of the Flight Recorder: retention, eviction (capacity / memory limit / subordination to the Layer 1 window), and Capture of both layers.</summary>
/// <remarks><see cref="ProjectFlightRecorderTests"/> owns the contract of Layer 1 (Activity Diff, Baseline), and <see cref="RingBufferTests"/> owns the underlying ring buffer.</remarks>
public sealed class ProjectFlightRecorderTraceTests
{
    private const int StatementCount = 40;
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000007");

    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-04T12:00:00+00:00");

    private static ProjectFlightRecorder CreateRecorder(int ringTicks = 8, long traceMemoryLimitBytes = 1 << 20)
        => new(StatementCount, new FlightRecorderRetention(ringTicks, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: traceMemoryLimitBytes, CheckpointIntervalTicks: 0));

    private static DateTimeOffset TimeOf(ulong tickSeq) => BaseTime.AddMilliseconds(tickSeq * 100.0);

    private static TraceHitEntry Hit(int statementId, string summary = "42")
        => new(BuildId, statementId, ThreadId: 1, TimeOf(0), [new VariableNode("x", "System.Int32", summary, VariableKind.Primitive, [])]);

    private static void RecordActivity(ProjectFlightRecorder recorder, ulong tickSeq, params int[] statementIds)
    {
        var words = new int[(StatementCount + 31) / 32];
        foreach (var statementId in statementIds)
        {
            words[statementId / 32] |= 1 << (statementId % 32);
        }

        recorder.Record(words, tickSeq, TimeOf(tickSeq));
    }

    private static void RecordTrace(ProjectFlightRecorder recorder, ulong tickSeq, params TraceHitEntry[] hits)
        => recorder.RecordTraceTick(tickSeq, TimeOf(tickSeq), hits, []);

    private static IReadOnlyList<ulong> TraceTicks(ProjectFlightRecorder recorder)
        => [.. recorder.Capture().TraceTickRecords.Select(record => record.TickSeq)];

    /// <summary>The estimated number of bytes when the hits are made into one record (to build memory limits in units of records).</summary>
    private static long BytesOf(params TraceHitEntry[] hits)
    {
        var recorder = CreateRecorder();
        RecordTrace(recorder, tickSeq: 1, hits);
        return recorder.TraceBytes;
    }

    [Fact]
    public void RecordTraceTick_ShouldKeepRecordsOldestFirst_HoldingHitReferencesWithoutCopy()
    {
        var recorder = CreateRecorder();
        var hit = Hit(1);

        RecordTrace(recorder, tickSeq: 10, hit);
        RecordTrace(recorder, tickSeq: 11, Hit(2));

        Assert.Equal([10ul, 11ul], TraceTicks(recorder));
        var first = recorder.Capture().TraceTickRecords.First();
        Assert.Equal(TimeOf(10), first.TickAt);
        Assert.Same(hit.Locals[0], Assert.Single(Assert.Single(first.Hits()).Locals));
    }

    /// <summary>An element whose expression is a Locals variable itself only points to the same instance in Locals, so its value is not counted twice.</summary>
    [Fact]
    public void RecordTraceTick_ShouldNotCountWatchExpressionTwice_WhenItPointsAtTheLocal()
    {
        var local = new VariableNode("order", "Order", "{Order}", VariableKind.Object, []);
        var copy = local with { };
        TraceHitEntry HitWatching(VariableNode watched) => new(BuildId, 1, ThreadId: 1, TimeOf(0), [local]) { WatchExpressions = [watched] };

        var withoutWatch = BytesOf(new TraceHitEntry(BuildId, 1, ThreadId: 1, TimeOf(0), [local]));
        var shared = BytesOf(HitWatching(local));
        var copied = BytesOf(HitWatching(copy));

        // A duplicate adds one value (the fixed part of the node + the characters). The same instance adds only one reference.
        Assert.Equal(8, shared - withoutWatch);
        Assert.True(copied - withoutWatch > 72, $"copied: {copied - withoutWatch}");
    }

    [Fact]
    public void RecordTraceTick_ShouldNotConsumeSlot_WhenTickHasNoLayer2Facts()
    {
        var recorder = CreateRecorder();

        recorder.RecordTraceTick(tickSeq: 10, TimeOf(10), [], []);

        Assert.Equal(0, recorder.TraceCount);
        Assert.Equal(0, recorder.TraceBytes);
    }

    [Fact]
    public void RecordTraceTick_ShouldKeepWaitEventsSourceLossesAndHeld_WithoutHits()
    {
        var recorder = CreateRecorder();
        var waitStart = new WaitStartEntry(BuildId, StatementId: 3, ThreadId: 7, TimeOf(10), LimitMs: null, Seq: 4);
        var sourceLoss = ObservationLossEntry.FromSource(BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 9, toTickSeq: 10, count: 5, firstSeq: 5);
        var held = HeldLists.Of(HeldLists.Thread(3, threadId: 7, TimeOf(10), startSeq: 4));

        recorder.RecordTraceTick(tickSeq: 10, TimeOf(10), [waitStart], [sourceLoss], held);

        var record = Assert.Single(recorder.Capture().TraceTickRecords);
        Assert.Empty(record.Hits());
        Assert.Equal(waitStart, Assert.Single(record.Events));
        Assert.Equal(sourceLoss, Assert.Single(record.Losses));
        Assert.Same(held, record.Held);
    }

    [Fact]
    public void RecordTraceTick_ShouldEvictOldest_WhenRingTicksIsExceeded_AndAdvanceRetainedFrom()
    {
        var recorder = CreateRecorder(ringTicks: 2);

        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordTrace(recorder, tickSeq: 11, Hit(2));
        RecordTrace(recorder, tickSeq: 12, Hit(3));

        Assert.Equal([11ul, 12ul], TraceTicks(recorder));
        Assert.Equal(11ul, recorder.Capture().TraceRetainedFromTickSeq);
    }

    [Fact]
    public void RecordTraceTick_ShouldEvictOldestRecords_UntilEstimatedBytesFitMemoryLimit()
    {
        var bytesPerRecord = BytesOf(Hit(1));
        var recorder = CreateRecorder(traceMemoryLimitBytes: bytesPerRecord * 2);

        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordTrace(recorder, tickSeq: 11, Hit(2));
        RecordTrace(recorder, tickSeq: 12, Hit(3));

        // The third record exceeds the limit (2 records), and only the oldest, tick 10, is discarded. The running total subtracts what was discarded.
        Assert.Equal([11ul, 12ul], TraceTicks(recorder));
        Assert.Equal(bytesPerRecord * 2, recorder.TraceBytes);
        Assert.Equal(11ul, recorder.Capture().TraceRetainedFromTickSeq);
    }

    [Fact]
    public void RecordTraceTick_ShouldEvictSeveralRecordsAtOnce_WhenOneLargeRecordArrives()
    {
        var small = BytesOf(Hit(1));
        var largeHits = new[] { Hit(3, new string('v', 200)), Hit(4, new string('v', 200)) };
        var recorder = CreateRecorder(traceMemoryLimitBytes: BytesOf(largeHits) + small / 2);
        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordTrace(recorder, tickSeq: 11, Hit(2));

        // The large record alone fits within the limit, but cannot coexist with even one small record, so ticks 10 and 11 are discarded at once.
        RecordTrace(recorder, tickSeq: 12, largeHits);

        Assert.Equal([12ul], TraceTicks(recorder));
        Assert.Equal(12ul, recorder.Capture().TraceRetainedFromTickSeq);
    }

    [Fact]
    public void RecordTraceTick_ShouldDropTheRecordItself_WhenItAloneExceedsMemoryLimit()
    {
        var bytesPerRecord = BytesOf(Hit(1));
        var recorder = CreateRecorder(traceMemoryLimitBytes: bytesPerRecord - 1);

        RecordTrace(recorder, tickSeq: 10, Hit(1));

        // The memory limit is a strict limit. A record that exceeds it alone is not kept, and only the boundary (complete from tick 11 on) remains.
        Assert.Equal(0, recorder.TraceCount);
        Assert.Equal(0, recorder.TraceBytes);
        Assert.Equal(11ul, recorder.Capture().TraceRetainedFromTickSeq);
    }

    [Fact]
    public void Record_ShouldPruneTraceRecordsOlderThanLayer1Window_AligningRetainedFromToWindowBegin()
    {
        var recorder = CreateRecorder(ringTicks: 2);
        RecordActivity(recorder, tickSeq: 10, 1);
        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordActivity(recorder, tickSeq: 11, 2);
        RecordTrace(recorder, tickSeq: 11, Hit(2));

        // When Layer 1 evicts the diff of tick 10, the head of the window becomes 11, and tick 10 of Layer 2 is also discarded within the same Record.
        RecordActivity(recorder, tickSeq: 12, 3);

        var history = recorder.Capture();
        // The boundary only aligns to the head of the window (11), and [Begin, RetainedFrom - 1] is empty = there is no loss inside the window.
        Assert.Equal(11ul, history.BeginTickSeq);
        Assert.Equal([11ul], history.TraceTickRecords.Select(record => record.TickSeq));
        Assert.Equal(11ul, history.TraceRetainedFromTickSeq);
    }

    [Fact]
    public void Record_ShouldNotPruneTraceRecords_WhileLayer1RingIsNotFull()
    {
        var recorder = CreateRecorder(ringTicks: 4);
        RecordTrace(recorder, tickSeq: 5, Hit(1));
        RecordActivity(recorder, tickSeq: 10, 1);
        RecordActivity(recorder, tickSeq: 11, 2);

        // While Layer 1 has not evicted anything, the head of the window is not fixed, so Layer 2 records older than the oldest of Layer 1 also remain.
        Assert.Equal([5ul], TraceTicks(recorder));
    }

    [Fact]
    public void Capture_ShouldSnapshotBothLayersAtOnce_UnaffectedByLaterRecords()
    {
        var recorder = CreateRecorder(ringTicks: 2);
        RecordActivity(recorder, tickSeq: 10, 1);
        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordActivity(recorder, tickSeq: 11, 2);
        RecordTrace(recorder, tickSeq: 11, Hit(2));

        var history = recorder.Capture();
        RecordActivity(recorder, tickSeq: 12, 3);
        RecordTrace(recorder, tickSeq: 12, Hit(3));

        Assert.Equal([10ul, 11ul], history.Diffs.Select(diff => diff.TickSeq));
        Assert.Equal([10ul, 11ul], history.TraceTickRecords.Select(record => record.TickSeq));
        Assert.Equal(1, Assert.Single(history.TraceTickRecords[0].Hits()).StatementId);
    }

    /// <summary>With a window size of 0, no history can be kept. The boundary moves to the one after the latest, and ticks before it are said to be "unknown" (never claim "complete from the start").</summary>
    [Fact]
    public void RecordTraceTick_ShouldMoveTheBoundary_WhenTheWindowIsZero()
    {
        var recorder = CreateRecorder(ringTicks: 0);

        RecordTrace(recorder, tickSeq: 10, Hit(1));

        Assert.Equal(0, recorder.TraceCount);
        Assert.Equal(11ul, recorder.Capture().TraceRetainedFromTickSeq);
    }

    [Fact]
    public void RecordTraceTick_ShouldBeDisabled_WhenTraceMemoryLimitIsZero()
    {
        var recorder = CreateRecorder(traceMemoryLimitBytes: 0);

        RecordTrace(recorder, tickSeq: 10, Hit(1));

        Assert.Equal(0, recorder.TraceCount);
        Assert.Equal(0, recorder.TraceBytes);
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldReturnRecordsInsideRange_OldestFirst()
    {
        var recorder = CreateRecorder();
        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordTrace(recorder, tickSeq: 11, Hit(2));
        RecordTrace(recorder, tickSeq: 13, Hit(3));
        RecordTrace(recorder, tickSeq: 14, Hit(4));

        var history = recorder.CaptureTraceTickHistory(fromTickSeq: 11, toTickSeq: 13);

        Assert.Equal([11ul, 13ul], history.Records.Select(record => record.TickSeq));
        Assert.Equal(11ul, history.RequestedFromTickSeq);
        Assert.Equal(13ul, history.RequestedToTickSeq);
        Assert.False(history.IsHeadTruncated);
        Assert.False(history.IsTailPending);
        Assert.Equal(14ul, history.LatestObservedTickSeq);
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldReportHeadTruncated_WhenRangeStartsBeforeRetainedFrom()
    {
        var recorder = CreateRecorder(ringTicks: 2);
        RecordTrace(recorder, tickSeq: 10, Hit(1));
        RecordTrace(recorder, tickSeq: 11, Hit(2));
        RecordTrace(recorder, tickSeq: 12, Hit(3));

        var history = recorder.CaptureTraceTickHistory(fromTickSeq: 9, toTickSeq: 12);

        // Tick 10 has already been evicted by capacity. The request goes before the boundary (11), so a head truncation is reported.
        Assert.Equal([11ul, 12ul], history.Records.Select(record => record.TickSeq));
        Assert.Equal(11ul, history.RetainedFromTickSeq);
        Assert.True(history.IsHeadTruncated);
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldReportTailPending_WhenRangeEndsAfterLatestObservedTick()
    {
        var recorder = CreateRecorder();
        RecordActivity(recorder, tickSeq: 12, 1);
        RecordTrace(recorder, tickSeq: 10, Hit(1));

        var history = recorder.CaptureTraceTickHistory(fromTickSeq: 10, toTickSeq: 20);

        // The latest observed tick is the newer of the two layers (12 of Layer 1). Anything after it "has not come yet".
        Assert.Equal(12ul, history.LatestObservedTickSeq);
        Assert.True(history.IsTailPending);
        Assert.False(history.IsHeadTruncated);
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldReturnEmpty_WhenNothingRecorded_OrRangeIsInverted()
    {
        var recorder = CreateRecorder();

        var empty = recorder.CaptureTraceTickHistory(fromTickSeq: 1, toTickSeq: 10);
        RecordTrace(recorder, tickSeq: 5, Hit(1));
        var inverted = recorder.CaptureTraceTickHistory(fromTickSeq: 6, toTickSeq: 4);

        Assert.Empty(empty.Records);
        Assert.Equal(0ul, empty.LatestObservedTickSeq);
        Assert.True(empty.IsTailPending);
        Assert.Empty(inverted.Records);
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldBeUnaffectedByLaterRecords()
    {
        var recorder = CreateRecorder(ringTicks: 2);
        RecordTrace(recorder, tickSeq: 10, Hit(1));

        var history = recorder.CaptureTraceTickHistory(fromTickSeq: 10, toTickSeq: 10);
        RecordTrace(recorder, tickSeq: 11, Hit(2));
        RecordTrace(recorder, tickSeq: 12, Hit(3));

        Assert.Equal([10ul], history.Records.Select(record => record.TickSeq));
        Assert.Equal(0ul, history.RetainedFromTickSeq);
    }

    [Fact]
    public async Task Capture_ShouldSeeConsistentWindowAcrossLayers_WhileRecordingConcurrently()
    {
        const int ticks = 2_000;
        var recorder = CreateRecorder(ringTicks: 16);
        var ct = TestContext.Current.CancellationToken;

        var writer = Task.Run(() =>
        {
            for (var tick = 1ul; tick <= ticks; tick++)
            {
                RecordActivity(recorder, tick, (int)(tick % StatementCount));
                RecordTrace(recorder, tick, Hit((int)(tick % StatementCount)));
            }
        }, ct);

        var captures = 0;
        while (!writer.IsCompleted)
        {
            var history = recorder.Capture();
            captures++;

            // Both layers are copied at the same instant, so the Layer 2 ticks always fall within the Layer 1 window [Begin, End] and increase monotonically from the oldest.
            var traceTicks = history.TraceTickRecords.Select(record => record.TickSeq).ToList();
            Assert.Equal(traceTicks.OrderBy(tick => tick), traceTicks);
            if (traceTicks.Count > 0)
            {
                Assert.True(traceTicks[0] >= history.BeginTickSeq, $"trace {traceTicks[0]} < begin {history.BeginTickSeq}");
                Assert.True(traceTicks[^1] <= history.EndTickSeq, $"trace {traceTicks[^1]} > end {history.EndTickSeq}");
            }
        }

        await writer;
        Assert.True(captures > 0);
        Assert.Equal(16, recorder.Count);
        Assert.Equal(16, recorder.TraceCount);
    }
}
