using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using System.Diagnostics;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

public sealed class MonotonicTimeAnchorTests
{
    // A fixed wall clock with µs precision (6 decimal places). Also confirms that the conversion does not lose precision.
    private static readonly DateTimeOffset WallClock = DateTimeOffset.Parse("2026-08-29T12:00:00.123456+09:00");

    [Fact]
    public void ToUnixTimeMicros_ShouldReturnAnchorWallClock_WhenTimestampEqualsAnchor()
    {
        var anchor = new MonotonicTimeAnchor(WallClock, monotonicTimestamp: 1_000_000);

        Assert.Equal(UnixMicrosOf(WallClock), anchor.ToUnixTimeMicros(1_000_000));
    }

    [Fact]
    public void ToUnixTimeMicros_ShouldSubtractElapsed_WhenTimestampIsExactlyOneSecondBefore()
    {
        var anchor = new MonotonicTimeAnchor(WallClock, monotonicTimestamp: Stopwatch.Frequency * 2);

        // A hit exactly 1 second (= Frequency ticks) earlier becomes wall clock − 1s (the fixed value removes the dependence on Frequency).
        Assert.Equal(UnixMicrosOf(WallClock.AddSeconds(-1)), anchor.ToUnixTimeMicros(Stopwatch.Frequency));
    }

    private static long UnixMicrosOf(DateTimeOffset value) => (value - DateTimeOffset.UnixEpoch).Ticks / 10;
}
