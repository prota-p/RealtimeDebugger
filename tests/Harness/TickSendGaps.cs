using System.Globalization;
using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Harness;

/// <summary>
/// Summarizes, from the diagnostic lines of a failed test, the gaps in the interval at which the debuggee sends ticks (material for reading a failed run in one go).
/// </summary>
/// <remarks>
/// The material is the one Debug line that the instrumentation outputs per tick (the time and the tick number). If the numbers are consecutive but the times have a gap, the sender (debuggee) had stalled.
/// Stalls of the receiver (the debugger inside the test process) are written separately by <see cref="ProcessStallWatch"/>.
/// With two or more debuggees the lines are mixed, so only pairs with consecutive numbers are counted.
/// </remarks>
internal static partial class TickSendGaps
{
    /// <summary>Gaps of this length or more are included. A tick comes every 100 ms, so this picks up only stalls that are an order of magnitude off (1 second, the same as <see cref="ProcessStallWatch"/>).</summary>
    private static readonly TimeSpan Reported = TimeSpan.FromSeconds(1);

    private const int Shown = 5;

    private const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff";

    /// <summary>The lines of the summary (1 heading line + several lines in descending order of gap). Empty if there are no tick lines.</summary>
    public static IReadOnlyList<string> Summarize(IReadOnlyList<string> diagnosticLines)
    {
        var ticks = 0;
        var gaps = new List<(TimeSpan Gap, long Seq, DateTime From, DateTime To)>();
        (long Seq, DateTime At)? previous = null;

        foreach (var line in diagnosticLines)
        {
            if (TickLine().Match(line) is not { Success: true } match
                || !DateTime.TryParseExact(match.Groups[1].Value, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            {
                continue;
            }

            ticks++;
            var seq = long.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (previous is { } before && seq == before.Seq + 1 && at - before.At >= Reported)
            {
                gaps.Add((at - before.At, seq, before.At, at));
            }

            previous = (seq, at);
        }

        if (ticks == 0)
        {
            return [];
        }

        List<string> summary = [$"--- debuggee tick send gaps (>= {Reported.TotalSeconds:0}s): {(gaps.Count == 0 ? "none" : gaps.Count)} in {ticks} ticks ---"];
        summary.AddRange(gaps
            .OrderByDescending(gap => gap.Gap)
            .Take(Shown)
            .Select(gap => $"  {gap.Gap.TotalSeconds:0.0}s before TickSeq={gap.Seq} ({gap.From:HH:mm:ss.fff} -> {gap.To:HH:mm:ss.fff})"));
        return summary;
    }

    [GeneratedRegex(@"^\[DebugeeStdOut\] (\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) \[DBG\] .*Enqueued ObservationTick: .*TickSeq=(\d+)")]
    private static partial Regex TickLine();
}
