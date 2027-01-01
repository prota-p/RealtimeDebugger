using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Immutable entry that bundles the Locals, Capture Context, and Tracepoint activation epoch captured by the same TraceHit.</summary>
/// <remarks>
/// A cache slot atomically reads and writes only the single reference to this entry, so the structure guarantees that
/// Values / CaptureContext / epoch from different TraceHits are never mixed.
/// The entry itself is immutable, but the elements of Values are live references, not frozen values.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class LatestTraceValueSnapshot
{
    public LatestTraceValueSnapshot(object?[] values, CaptureContextToken captureContext, int tracepointActivationEpoch)
    {
        Values = values ?? throw new ArgumentNullException(nameof(values));
        CaptureContext = captureContext;
        TracepointActivationEpoch = tracepointActivationEpoch;
    }

    /// <summary>The captured Locals. The array is immutable per TraceHit (by contract, the writer does not touch it after publish).</summary>
    public object?[] Values { get; }

    public CaptureContextToken CaptureContext { get; }

    /// <summary>Activation epoch of the statement, read by the capture when it checked whether it was enabled. If it does not match the current value, the entry is stale and is not evaluated.</summary>
    public int TracepointActivationEpoch { get; }
}
