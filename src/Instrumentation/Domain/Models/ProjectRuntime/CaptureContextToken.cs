using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Opaque token that represents the ambient execution context at the time Locals were captured. Bundled in the Latest Trace Value Snapshot; indicates where to request the start of an Inspect evaluation.</summary>
/// <remarks>
/// Wraps the Infrastructure handle (SynchronizationContext etc.) opaquely as object? so as not to bring it into Domain.
/// A best-effort hint, not proof of the owning thread (observation-values.md「Inspect の評価モデル」).
/// It is held inline as a readonly struct, not a class, to limit the additional allocation per TraceHit to
/// one snapshot entry.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct CaptureContextToken
{
    /// <summary>Token that represents an environment without a Capture Context (no SynchronizationContext, etc.).</summary>
    public static CaptureContextToken None => default;

    public CaptureContextToken(object? handle, int capturingThreadId)
    {
        Handle = handle;
        CapturingThreadId = capturingThreadId;
    }

    /// <summary>Opaque handle interpreted by Infrastructure. Domain does not interpret its contents.</summary>
    public object? Handle { get; }

    /// <summary>ManagedThreadId of the thread that ran the capture (0 = unknown). A clue for delivering an Inspect to the Wait-only endpoint when the originating thread is held at a WaitPoint.</summary>
    public int CapturingThreadId { get; }

    public bool HasContext => Handle != null;
}
