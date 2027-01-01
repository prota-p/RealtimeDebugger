using System;
using System.Diagnostics;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Translation anchor that converts monotonic clock values (Stopwatch timestamps) to wall clock (UNIX microseconds).</summary>
/// <remarks>
/// On a hit, only the monotonic clock is read, and everything is converted at once with this anchor at flush (the wall clock is never read on the hot path;
/// time going backwards because of NTP correction does not get in between hits either). The pair of wall clock and monotonic clock is fixed at the time it is taken.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct MonotonicTimeAnchor
{
    // UtcTicks of 1970-01-01T00:00:00Z (netstandard2.0 has no DateTimeOffset.UnixEpoch).
    private const long UnixEpochTicks = 621_355_968_000_000_000L;

    private readonly long _wallClockUnixMicros;
    private readonly long _monotonicTimestamp;

    public MonotonicTimeAnchor(DateTimeOffset wallClock, long monotonicTimestamp)
    {
        _wallClockUnixMicros = (wallClock.UtcTicks - UnixEpochTicks) / 10;
        _monotonicTimestamp = monotonicTimestamp;
    }

    /// <summary>Creates an anchor by taking the wall clock and the monotonic clock at the same time (called only once per flush).</summary>
    public static MonotonicTimeAnchor Capture(DateTimeOffset wallClock)
        => new MonotonicTimeAnchor(wallClock, Stopwatch.GetTimestamp());

    public long ToUnixTimeMicros(long monotonicTimestamp)
    {
        // The order multiplication → division keeps µs precision (the difference from the anchor is at most about a tick interval, so it does not overflow).
        var elapsedMicros = (_monotonicTimestamp - monotonicTimestamp) * 1_000_000L / Stopwatch.Frequency;
        return _wallClockUnixMicros - elapsedMicros;
    }
}
