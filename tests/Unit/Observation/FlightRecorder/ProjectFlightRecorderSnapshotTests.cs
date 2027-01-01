using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>Unit tests of the Flight Recorder reader (Layer 1 tick ranges, the Observation Snapshot at tick T, checkpoints).</summary>
/// <remarks>
/// Pins the identity "the snapshot at any tick = the snapshot copied live up to that tick" by comparison with a reference model that folds ticks one by one
/// (the same rules as the UI store: Layer 1 is the last hit of executed_bits, Layer 2 is the last hit in arrival order within the tick).
/// <see cref="ProjectFlightRecorderTests"/> / <see cref="ProjectFlightRecorderTraceTests"/> own the contract of the recording side (retention, eviction).
/// </remarks>
public sealed class ProjectFlightRecorderSnapshotTests
{
    private const int StatementCount = 40;
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000009");
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-06T12:00:00+00:00");

    private static ProjectFlightRecorder CreateRecorder(int ringTicks = 16, int checkpointIntervalTicks = 0, long traceMemoryLimitBytes = 1 << 20)
        => new(StatementCount, new FlightRecorderRetention(ringTicks, MemoryLimitBytes: 1 << 20, traceMemoryLimitBytes, checkpointIntervalTicks));

    private static DateTimeOffset TimeOf(ulong tickSeq) => BaseTime.AddMilliseconds(tickSeq * 100.0);

    private static TraceHitEntry Hit(int statementId, string summary)
        => new(BuildId, statementId, ThreadId: 1, TimeOf(0), [new VariableNode("x", "System.Int32", summary, VariableKind.Primitive, [])]);

    private static int[] BitsOf(params int[] statementIds)
    {
        var words = new int[(StatementCount + 31) / 32];
        foreach (var statementId in statementIds)
        {
            words[statementId / 32] |= 1 << (statementId % 32);
        }

        return words;
    }

    /// <summary>The input of one tick. It is recorded in the same order as a live tick (Layer 1 → Layer 2), and folded into the reference model in the same order.</summary>
    private sealed record Tick(ulong TickSeq, int[] Executed, TraceHitEntry[] Hits);

    private static Tick TickOf(ulong tickSeq, int[] executed, params TraceHitEntry[] hits) => new(tickSeq, executed, hits);

    private static void Record(ProjectFlightRecorder recorder, Tick tick)
    {
        recorder.Record(tick.Executed, tick.TickSeq, TimeOf(tick.TickSeq));
        recorder.RecordTraceTick(tick.TickSeq, TimeOf(tick.TickSeq), tick.Hits, []);
    }

    /// <summary>The reference model: the accumulation of ticks folded one by one (the same rules as ApplyActivity / ApplyTraceHits of the UI store).</summary>
    private static (ulong[] LastHit, RecordedTraceValue?[] Latest) FoldReference(IEnumerable<Tick> ticks, ulong upTo)
    {
        var lastHit = new ulong[StatementCount];
        var latest = new RecordedTraceValue?[StatementCount];
        foreach (var tick in ticks.Where(tick => tick.TickSeq <= upTo))
        {
            for (var statementId = 0; statementId < StatementCount; statementId++)
            {
                if ((tick.Executed[statementId / 32] & (1 << (statementId % 32))) != 0)
                {
                    lastHit[statementId] = tick.TickSeq;
                }
            }

            foreach (var hit in tick.Hits)
            {
                latest[hit.StatementId] = new RecordedTraceValue(tick.TickSeq, hit);
            }
        }

        return (lastHit, latest);
    }

    private static void AssertSameAsReference(ObservationSnapshot snapshot, IReadOnlyList<Tick> ticks)
    {
        var (lastHit, latest) = FoldReference(ticks, snapshot.TickSeq);
        Assert.Equal(lastHit, snapshot.LastHitByStatement.ToArray());
        for (var statementId = 0; statementId < StatementCount; statementId++)
        {
            if (snapshot.LatestTraceStatusOf(statementId) == LatestTraceStatus.Unknown)
            {
                // "Unknown" appears only for statements whose last hit is in the range that could not be folded (the range where only Layer 2 was discarded).
                var unknown = Assert.NotNull(snapshot.TraceUnknownRange);
                Assert.InRange(lastHit[statementId], Math.Max(unknown.FromTickSeq, 1), unknown.ToTickSeq);
                continue;
            }

            Assert.Equal(latest[statementId]?.TickSeq, snapshot.LatestTraceOf(statementId)?.TickSeq);
            Assert.Equal(latest[statementId]?.Hit.Locals[0].Summary, snapshot.LatestTraceOf(statementId)?.Hit.Locals[0].Summary);
        }
    }

    private static IReadOnlyList<Tick> Scenario()
    {
        var ticks = new List<Tick>();
        for (ulong tick = 1; tick <= 30; tick++)
        {
            // Ticks that are multiples of 3 have no hits (they consume no slot). The statements rotate with the tick.
            if (tick % 3 == 0)
            {
                continue;
            }

            var a = (int)(tick % 7);
            var b = 10 + (int)(tick % 5);
            var hits = tick % 2 == 0
                ? new[] { Hit(a, $"a@{tick}"), Hit(b, $"b@{tick}"), Hit(a, $"a2@{tick}") }
                : [Hit(b, $"b@{tick}")];
            ticks.Add(TickOf(tick, BitsOf(a, b), hits));
        }

        return ticks;
    }

    [Fact]
    public void CaptureActivityTickHistory_ShouldReturnDiffsInRange_WithBoundaries()
    {
        var recorder = CreateRecorder(ringTicks: 4);
        foreach (var tick in new ulong[] { 10, 11, 12, 13, 14, 15 })
        {
            recorder.Record(BitsOf((int)(tick % 5)), tick, TimeOf(tick));
        }

        // Ring of 4: 10 and 11 are evicted into the Baseline.
        var history = recorder.CaptureActivityTickHistory(fromTickSeq: 9, toTickSeq: 20);

        Assert.Equal([12ul, 13ul, 14ul, 15ul], history.Diffs.Select(diff => diff.TickSeq));
        Assert.Equal(12ul, history.RetainedFromTickSeq);
        Assert.Equal(15ul, history.LatestObservedTickSeq);
        Assert.True(history.IsHeadTruncated);
        Assert.True(history.IsTailPending);

        var inner = recorder.CaptureActivityTickHistory(fromTickSeq: 13, toTickSeq: 14);
        Assert.Equal([13ul, 14ul], inner.Diffs.Select(diff => diff.TickSeq));
        Assert.False(inner.IsHeadTruncated);
        Assert.False(inner.IsTailPending);
    }

    [Fact]
    public void CaptureActivityTickHistory_ShouldReportCompleteFromRunStart_WhenNothingWasEvicted()
    {
        var recorder = CreateRecorder();
        recorder.Record(BitsOf(1), 5, TimeOf(5));

        var history = recorder.CaptureActivityTickHistory(1, 5);

        Assert.Equal(0ul, history.RetainedFromTickSeq);
        Assert.False(history.IsHeadTruncated);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    public void CaptureSnapshot_ShouldEqualIncrementalFold_AtEveryTick_WithAndWithoutCheckpoints(int checkpointIntervalTicks)
    {
        var recorder = CreateRecorder(ringTicks: 64, checkpointIntervalTicks);
        var ticks = Scenario();
        foreach (var tick in ticks)
        {
            Record(recorder, tick);
        }

        for (ulong at = 0; at <= 32; at++)
        {
            var snapshot = recorder.CaptureSnapshot(at);
            Assert.NotNull(snapshot);
            AssertSameAsReference(snapshot, ticks);

            // The record of T itself is included only when T has hits.
            var own = ticks.SingleOrDefault(tick => tick.TickSeq == at);
            Assert.Equal(own?.TickSeq, snapshot.Activity?.TickSeq);
            Assert.Equal(own?.TickSeq, snapshot.Trace?.TickSeq);
            Assert.Null(snapshot.TraceUnknownRange);
            Assert.Equal(29ul, snapshot.LatestObservedTickSeq);
        }

        Assert.Equal(checkpointIntervalTicks == 0, recorder.CheckpointCount == 0);
    }

    [Fact]
    public void CaptureSnapshot_ShouldStartFromBaseline_AfterEviction_AndRefuseTicksBeforeIt()
    {
        var recorder = CreateRecorder(ringTicks: 8, checkpointIntervalTicks: 3);
        var ticks = Scenario();
        foreach (var tick in ticks)
        {
            Record(recorder, tick);
        }

        // Only 8 of the 20 diffs remain (tick 19 is the oldest). The Baseline is as of tick 17 (the last evicted diff), so snapshots before it cannot be made.
        var oldest = recorder.Capture().Diffs[0].TickSeq;
        Assert.Equal(19ul, oldest);
        Assert.Null(recorder.CaptureSnapshot(16));

        for (var at = 17ul; at <= 30; at++)
        {
            var snapshot = recorder.CaptureSnapshot(at);
            Assert.NotNull(snapshot);
            AssertSameAsReference(snapshot, ticks);
        }

        // Checkpoints before the Baseline are discarded, and only those at or after the Baseline remain.
        Assert.True(recorder.CheckpointCount > 0);
        Assert.Equal(18ul, recorder.CaptureActivityTickHistory(1, 30).RetainedFromTickSeq);

        // Even without checkpoints, records discarded from the window are folded into the state at the start, so the values of statements last executed outside the window are also known.
        var plain = CreateRecorder(ringTicks: 8);
        foreach (var tick in ticks)
        {
            Record(plain, tick);
        }

        for (var at = 17ul; at <= 30; at++)
        {
            var snapshot = plain.CaptureSnapshot(at)!;
            Assert.Null(snapshot.TraceUnknownRange);
            AssertSameAsReference(snapshot, ticks);
        }
    }

    [Fact]
    public void CaptureSnapshot_ShouldKeepLatestValues_WhenTheirRecordsWereDroppedByMemoryLimit()
    {
        // Layer 2 can hold only 2 records. The window of Layer 1 is wide.
        var big = Hit(4, new string('v', 200));
        var recorder = CreateRecorder(ringTicks: 64, checkpointIntervalTicks: 0, traceMemoryLimitBytes: TraceBytesOf(big) + TraceBytesOf(Hit(3, "three")) + 1);
        Record(recorder, TickOf(1, BitsOf(1), Hit(1, "one")));
        Record(recorder, TickOf(2, BitsOf(2), Hit(2, "two")));
        Record(recorder, TickOf(3, BitsOf(3), Hit(3, "three")));
        Record(recorder, TickOf(4, BitsOf(4), big));

        // The limit is big + three, so the records of ticks 1 and 2 were discarded (boundary = 3). The discarded records are folded into the state at the start.
        var snapshot = recorder.CaptureSnapshot(4);
        Assert.NotNull(snapshot);
        Assert.Null(snapshot.TraceUnknownRange);
        Assert.Equal("one", snapshot.LatestTraceOf(1)!.Hit.Locals[0].Summary);
        Assert.Equal("two", snapshot.LatestTraceOf(2)!.Hit.Locals[0].Summary);
        Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(1));
        Assert.Equal("three", snapshot.LatestTraceOf(3)!.Hit.Locals[0].Summary);
        // A statement that was never hit is "absent".
        Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(9));
        Assert.Equal(0ul, snapshot.LastHitSeqOf(9));
    }

    [Fact]
    public void CaptureSnapshot_ShouldSayNoValue_ForAStatementWithoutTracepoint_LastHitBeforeTheWindow()
    {
        // Statement 7 was executed but has no Tracepoint (no hit). Even after its diff leaves the window, it is "absent", not "unknown".
        var recorder = CreateRecorder(ringTicks: 2);
        Record(recorder, TickOf(1, BitsOf(7, 1), Hit(1, "one")));
        Record(recorder, TickOf(2, BitsOf(2), Hit(2, "two")));
        Record(recorder, TickOf(3, BitsOf(3), Hit(3, "three")));
        Record(recorder, TickOf(4, BitsOf(4), Hit(4, "four")));

        var snapshot = recorder.CaptureSnapshot(4)!;

        Assert.Equal(1ul, snapshot.LastHitSeqOf(7));
        Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(7));
        Assert.Null(snapshot.LatestTraceOf(7));
        Assert.Equal("one", snapshot.LatestTraceOf(1)!.Hit.Locals[0].Summary);
    }

    [Fact]
    public void CaptureSnapshot_ShouldStartFromTheTraceBaseline_WhenItIsNewerThanTheCheckpoint()
    {
        // The limit is big + a little. Ticks 1 to 4 all fit, but when big arrives, 1 to 4 are all discarded (boundary = 5).
        var big = Hit(5, new string('v', 2000));
        var recorder = CreateRecorder(ringTicks: 64, checkpointIntervalTicks: 3, traceMemoryLimitBytes: TraceBytesOf(big) + 100);
        Record(recorder, TickOf(1, BitsOf(1), Hit(1, "one")));
        Record(recorder, TickOf(2, BitsOf(2), Hit(2, "two")));
        Record(recorder, TickOf(3, BitsOf(3), Hit(3, "three")));
        // A checkpoint (as of tick 3) is placed right before tick 4 is recorded.
        Record(recorder, TickOf(4, BitsOf(4), Hit(4, "four")));
        Record(recorder, TickOf(5, BitsOf(5), big));

        // The state at the start (as of tick 4, with all the discarded 1 to 4 folded in) is newer than the checkpoint (tick 3), so folding starts from there. The value of 4 is also known.
        var snapshot = recorder.CaptureSnapshot(5);
        Assert.NotNull(snapshot);
        Assert.Null(snapshot.TraceUnknownRange);
        Assert.Equal("one", snapshot.LatestTraceOf(1)!.Hit.Locals[0].Summary);
        Assert.Equal("four", snapshot.LatestTraceOf(4)!.Hit.Locals[0].Summary);
        Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(4));
        Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(5));
    }

    [Fact]
    public void CaptureSnapshot_ShouldMarkOnlyHitsInTheDroppedRange_WhenSeekingInsideIt()
    {
        // Ticks 1 to 6 fit, but big at tick 7 makes 1 to 6 all be discarded (the Layer 2 boundary = 7, the state at the start is as of tick 6).
        // Checkpoints are placed as of tick 3 and tick 6.
        var big = Hit(7, new string('v', 2000));
        var recorder = CreateRecorder(ringTicks: 64, checkpointIntervalTicks: 3, traceMemoryLimitBytes: TraceBytesOf(big) + 100);
        for (ulong tick = 1; tick <= 6; tick++)
        {
            Record(recorder, TickOf(tick, BitsOf((int)tick), Hit((int)tick, $"v{tick}")));
        }

        Record(recorder, TickOf(7, BitsOf(7), big));

        // T = 5 is inside the discarded range. Folding starts from the checkpoint of tick 3, but the records of (3, 5] have been discarded, so only the hits in that range are unknown.
        var snapshot = recorder.CaptureSnapshot(5)!;
        Assert.Equal(new TickSeqRange(4, 5), snapshot.TraceUnknownRange);
        Assert.Equal("v3", snapshot.LatestTraceOf(3)!.Hit.Locals[0].Summary);
        Assert.NotEqual(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(3));
        Assert.Equal(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(4));
        Assert.Equal(LatestTraceStatus.Unknown, snapshot.LatestTraceStatusOf(5));
        Assert.Null(snapshot.LatestTraceOf(5));

        // For T = 6 the checkpoint (as of tick 6) has everything folded in, so there is no loss. The value of the future (tick 7) does not appear either.
        var atSix = recorder.CaptureSnapshot(6)!;
        Assert.Null(atSix.TraceUnknownRange);
        Assert.Equal("v6", atSix.LatestTraceOf(6)!.Hit.Locals[0].Summary);
        Assert.Null(atSix.LatestTraceOf(7));
    }

    [Fact]
    public void CaptureSnapshot_ShouldReturnCurrentState_WhenTickIsAfterLatestObserved()
    {
        var recorder = CreateRecorder(checkpointIntervalTicks: 2);
        var ticks = Scenario();
        foreach (var tick in ticks)
        {
            Record(recorder, tick);
        }

        var snapshot = recorder.CaptureSnapshot(1_000);

        Assert.NotNull(snapshot);
        AssertSameAsReference(snapshot, ticks);
        Assert.Null(snapshot.Activity);
        Assert.Null(snapshot.Trace);
        Assert.Equal(29ul, snapshot.LatestObservedTickSeq);
    }

    [Fact]
    public void CaptureSnapshot_ShouldNotShareArrays_WithCheckpoints()
    {
        var recorder = CreateRecorder(checkpointIntervalTicks: 2);
        Record(recorder, TickOf(1, BitsOf(1), Hit(1, "one")));
        Record(recorder, TickOf(2, BitsOf(2), Hit(2, "two")));
        Record(recorder, TickOf(3, BitsOf(3), Hit(3, "three")));

        var first = recorder.CaptureSnapshot(2);
        Record(recorder, TickOf(4, BitsOf(1), Hit(1, "again")));
        Record(recorder, TickOf(5, BitsOf(1)));
        var second = recorder.CaptureSnapshot(2);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.LastHitByStatement.ToArray(), second.LastHitByStatement.ToArray());
        Assert.Equal("one", second.LatestTraceOf(1)!.Hit.Locals[0].Summary);
    }

    private static long TraceBytesOf(TraceHitEntry hit)
    {
        var recorder = CreateRecorder();
        recorder.RecordTraceTick(1, TimeOf(1), [hit], []);
        return recorder.TraceBytes;
    }
}
