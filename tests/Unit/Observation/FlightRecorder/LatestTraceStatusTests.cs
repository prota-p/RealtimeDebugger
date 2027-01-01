using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>
/// How the answer to "what is the value of this statement at tick T?" (<see cref="LatestTraceStatus"/>) is decided.
/// It is decided by whether the value of the last execution was recorded, and an earlier recorded value is never substituted. The snapshot and the UI store both answer with this one rule.
/// </summary>
public sealed class LatestTraceStatusTests
{
    private static readonly TickSeqRange Dropped = new(20, 30);

    [Theory]
    // Not executed yet.
    [InlineData(0UL, null, false, LatestTraceStatus.NotExecuted)]
    // The value was recorded at the tick of the last execution.
    [InlineData(50UL, 50UL, false, LatestTraceStatus.Recorded)]
    // The value is one tick newer (the tick was sent right after the execution mark, and the value went into the next tick). Read as recorded.
    [InlineData(50UL, 51UL, false, LatestTraceStatus.Recorded)]
    // After the value was recorded, it executed without recording (after the Tracepoint was removed). The earlier value is not the value at T.
    [InlineData(60UL, 50UL, false, LatestTraceStatus.NotRecorded)]
    // Executed, but the value was never recorded.
    [InlineData(60UL, null, false, LatestTraceStatus.NotRecorded)]
    // The tick of the last execution is inside the range whose value records were discarded. Whether it was recorded is unknown.
    [InlineData(25UL, null, true, LatestTraceStatus.Unknown)]
    [InlineData(25UL, 10UL, true, LatestTraceStatus.Unknown)]
    // The ends of the range are inside the range.
    [InlineData(20UL, null, true, LatestTraceStatus.Unknown)]
    [InlineData(30UL, null, true, LatestTraceStatus.Unknown)]
    // If it executed outside the range, "not recorded" can be said even though there is a range.
    [InlineData(31UL, 10UL, true, LatestTraceStatus.NotRecorded)]
    // Even inside the range, it is recorded if the value of that tick exists.
    [InlineData(25UL, 25UL, true, LatestTraceStatus.Recorded)]
    public void LatestTraceStatusFor_ShouldAnswerByWhetherTheLastRunWasRecorded(
        ulong lastHitTickSeq, ulong? latestTraceTickSeq, bool hasDroppedRange, LatestTraceStatus expected)
    {
        var actual = ObservationSnapshot.LatestTraceStatusFor(lastHitTickSeq, latestTraceTickSeq, hasDroppedRange ? Dropped : null);

        Assert.Equal(expected, actual);
    }
}
