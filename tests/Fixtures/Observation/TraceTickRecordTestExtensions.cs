using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>Takes the trace events of a record by kind (so that tests can look at only the hits or only the waits).</summary>
public static class TraceTickRecordTestExtensions
{
    /// <summary>Only the hits among the trace events (in number order).</summary>
    public static IReadOnlyList<TraceHitEntry> Hits(this TraceTickRecord record) => [.. record.Events.OfType<TraceHitEntry>()];

    /// <summary>Only the starts and ends of waits among the trace events (in number order).</summary>
    public static IReadOnlyList<TraceEventEntry> Waits(this TraceTickRecord record) => [.. record.Events.Where(traceEvent => traceEvent is not TraceHitEntry)];
}
