using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>Assigns numbers to the trace events of records created in tests (the debuggee assigns the numbers, so trace events created by hand stay at 0).</summary>
public static class TraceEventNumbering
{
    /// <summary>Assigns a number to trace events without one (0), from the tick and the position: tick × 100 + position + 1 (the 2nd of tick 10 is 1002). Trace events that have a number stay as they are.</summary>
    public static TraceEventEntry[] Numbered(ulong tickSeq, IEnumerable<TraceEventEntry> events) =>
        [.. events.Select((traceEvent, index) => traceEvent.Seq != 0 ? traceEvent : traceEvent with { Seq = SeqOf(tickSeq, index) })];

    /// <summary>The number that <see cref="Numbered"/> assigns to the trace event at position <paramref name="index"/> in the tick.</summary>
    public static ulong SeqOf(ulong tickSeq, int index) => tickSeq * 100 + (ulong)index + 1;
}
