using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>A short entry point for appending a hit to the sequence of trace events in tests (in production, the orchestrator appends it).</summary>
internal static class TraceEventBufferTestExtensions
{
    public static ulong AppendHit(this TraceEventBuffer buffer, in TraceHitRecord hit) => buffer.Append(TraceEventRecord.Hit(hit));
}
