using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>Unit tests of the recording structure of the Flight Recorder (retention and eviction of Activity Diffs, folding into the Baseline, Capture).</summary>
/// <remarks><see cref="RingBufferTests"/> owns the contract of the underlying ring buffer itself.</remarks>
public sealed class ProjectFlightRecorderTests
{
    private const int StatementCount = 40;

    private static readonly FlightRecorderRetention LargeRetention = new(RingTicks: 8, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0);

    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-08-23T12:00:00+00:00");

    /// <summary>Records with a wall-clock time derived deterministically from the tick (equivalent to 100ms per tick).</summary>
    private static void Record(ProjectFlightRecorder recorder, int[] executedBitWords, ulong tickSeq)
        => recorder.Record(executedBitWords, tickSeq, BaseTime.AddMilliseconds(tickSeq * 100.0));

    private static int[] BitsOf(params int[] statementIds)
    {
        var words = new int[(StatementCount + 31) / 32];
        foreach (var statementId in statementIds)
        {
            words[statementId / 32] |= 1 << (statementId % 32);
        }

        return words;
    }

    private static IReadOnlyList<ulong> DiffTicks(ProjectFlightRecorder recorder)
        => [.. recorder.Capture().Diffs.Select(diff => diff.TickSeq)];

    [Fact]
    public void Record_ShouldKeepDiffsOldestFirst_AndLeaveBaselineEmpty()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, LargeRetention);

        Record(recorder, BitsOf(1, 5), tickSeq: 10);
        Record(recorder, BitsOf(2), tickSeq: 11);

        Assert.Equal([10ul, 11ul], DiffTicks(recorder));
        Assert.Equal(0ul, recorder.GetBaselineLastHitSeq(1));
        Assert.Equal(0ul, recorder.GetBaselineLastHitSeq(5));
    }

    [Fact]
    public void CaptureActivityTickHistory_ShouldCarryTheWindowCapacity_SoReadersCanCountWhatIsLeft()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, LargeRetention);
        Record(recorder, BitsOf(1), tickSeq: 10);
        Record(recorder, BitsOf(2), tickSeq: 12);

        var history = recorder.CaptureActivityTickHistory(12, ulong.MaxValue);

        // The window can hold 8 ticks that had activity. There is 1 from tick 12 on, so tick 12 leaves the window when 8 more have come in.
        Assert.Equal(8, history.WindowCapacity);
        Assert.Single(history.Diffs);
    }

    [Fact]
    public void Record_ShouldNotConsumeSlot_WhenTickHasNoHits()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, LargeRetention);

        Record(recorder, BitsOf(), tickSeq: 10);

        Assert.Equal(0, recorder.Count);
    }

    [Fact]
    public void Record_ShouldFoldEvictedOldestDiffIntoBaseline()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 2, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));

        Record(recorder, BitsOf(1, 5), tickSeq: 10);
        Record(recorder, BitsOf(2), tickSeq: 11);
        Record(recorder, BitsOf(3), tickSeq: 12);

        // The diff of tick 10 is evicted, and its contents (stmt 1, 5) become the Baseline = "the last hits as of the head of the ring".
        Assert.Equal([11ul, 12ul], DiffTicks(recorder));
        Assert.Equal(10ul, recorder.GetBaselineLastHitSeq(1));
        Assert.Equal(10ul, recorder.GetBaselineLastHitSeq(5));
        Assert.Equal(0ul, recorder.GetBaselineLastHitSeq(2));
    }

    [Fact]
    public void Record_ShouldOverwriteBaselineMonotonically_WhenSameStatementIsEvicted()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 1, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));

        Record(recorder, BitsOf(1), tickSeq: 10);
        Record(recorder, BitsOf(1), tickSeq: 11);
        Record(recorder, BitsOf(2), tickSeq: 12);

        // stmt 1 is evicted in the order tick 10 → 11, and the Baseline keeps the newer one (11).
        Assert.Equal(11ul, recorder.GetBaselineLastHitSeq(1));
    }

    /// <summary>Even if a word sequence longer than the Map arrives, only up to the word count of the Map is copied (the ring capacity is estimated from the word count of the Map, so copying at the arrived length would defeat the memory limit).</summary>
    [Fact]
    [Trait("Threat", "debuggee-message-robustness")]
    public void Record_ShouldTruncateWordsToTheStatementCount_WhenTheSnapshotIsLonger()
    {
        var recorder = new ProjectFlightRecorder(statementCount: 1, LargeRetention);
        var words = new int[1_000_000];
        Array.Fill(words, -1);

        recorder.Record(words, tickSeq: 10, BaseTime);

        var recorded = Assert.Single(recorder.Capture().Diffs);
        Assert.Single(recorded.ExecutedBitWords);
        Assert.Equal([0], StatementFlagBuffer.EnumerateSetBits(recorded.ExecutedBitWords, 1));
    }

    /// <summary>A tick with bits only beyond the word count of the Map is treated as a tick without hits (it uses no slot).</summary>
    [Fact]
    [Trait("Threat", "debuggee-message-robustness")]
    public void Record_ShouldNotConsumeSlot_WhenBitsAreSetOnlyBeyondTheStatementCount()
    {
        var recorder = new ProjectFlightRecorder(statementCount: 1, LargeRetention);
        var words = new int[64];
        words[63] = 1;

        recorder.Record(words, tickSeq: 10, BaseTime);

        Assert.Equal(0, recorder.Count);
    }

    /// <summary>A sequence shorter than the Map is accepted as is (positive control).</summary>
    [Fact]
    public void Record_ShouldAcceptShorterWords()
    {
        var recorder = new ProjectFlightRecorder(statementCount: 100, LargeRetention);

        recorder.Record([0b10], tickSeq: 10, BaseTime);

        var recorded = Assert.Single(recorder.Capture().Diffs);
        Assert.Equal([1], StatementFlagBuffer.EnumerateSetBits(recorded.ExecutedBitWords, 100));
    }

    [Fact]
    public void Record_ShouldCopyDiff_SoLaterCallerMutationDoesNotAffectIt()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, LargeRetention);
        var words = BitsOf(1);

        Record(recorder, words, tickSeq: 10);
        words[0] = 0;

        var recorded = Assert.Single(recorder.Capture().Diffs);
        Assert.Equal([1], StatementFlagBuffer.EnumerateSetBits(recorded.ExecutedBitWords, StatementCount));
    }

    [Fact]
    public void Capacity_ShouldBeTrimmedByMemoryLimit_AsInsurance()
    {
        // 40 statements → 2 words → 1 diff ≒ 2*4 + 64 = 72 bytes. A limit of 300 bytes → 4 diffs.
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 3000, MemoryLimitBytes: 300, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));

        Assert.Equal(4, recorder.Capacity);
    }

    [Fact]
    public void Capture_ShouldReturnImmutableCopyWithTickTimes_UnaffectedByLaterRecords()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 2, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        Record(recorder, BitsOf(1), tickSeq: 10);
        Record(recorder, BitsOf(2), tickSeq: 11);
        Record(recorder, BitsOf(3), tickSeq: 12);

        var history = recorder.Capture();
        Record(recorder, BitsOf(4), tickSeq: 13);

        // The state as of Capture (Begin=11, End=12, Baseline=the contents of tick10) does not change with later records.
        Assert.Equal(11ul, history.BeginTickSeq);
        Assert.Equal(12ul, history.EndTickSeq);
        Assert.Equal([11ul, 12ul], history.Diffs.Select(diff => diff.TickSeq));
        Assert.Equal(10ul, history.GetBaselineLastHitSeq(1));
        Assert.Equal(0ul, history.GetBaselineLastHitSeq(2));

        // Each diff keeps the wall-clock time of the tick (as given by the debuggee) unchanged.
        Assert.Equal(
            [BaseTime.AddMilliseconds(1100), BaseTime.AddMilliseconds(1200)],
            history.Diffs.Select(diff => diff.TickAt));
    }

    [Fact]
    public void Capture_ShouldReportEmpty_WhenNothingWasRecorded()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, LargeRetention);

        var history = recorder.Capture();

        Assert.True(history.IsEmpty);
    }

    /// <summary>
    /// The window size is 0 (the setting is rejected at startup, but the effective window becomes 0 when a project has many statements and the memory limit is less than even one diff).
    /// No history can be kept, but the diff is folded into the Baseline as if evicted immediately, and the boundary moves to the latest (never claim "complete from the start" while keeping nothing).
    /// </summary>
    [Fact]
    public void Record_ShouldFoldIntoBaselineAndMoveTheBoundary_WhenTheWindowIsZero()
    {
        var recorder = new ProjectFlightRecorder(StatementCount, new FlightRecorderRetention(RingTicks: 0, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));

        Record(recorder, BitsOf(1), tickSeq: 10);

        Assert.Equal(0, recorder.Capacity);
        Assert.Equal(0, recorder.Count);
        Assert.Equal(10ul, recorder.GetBaselineLastHitSeq(1));
        Assert.Equal(11ul, recorder.CaptureActivityTickHistory(1, 10).RetainedFromTickSeq);
    }
}
