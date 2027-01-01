using System.Collections.Concurrent;
using System.Collections.Generic;

namespace RealtimeDebugger.Instrumentation.Application.Control;

/// <summary>Table mapping a thread held at a WaitPoint gate (ManagedThreadId) → its Wait-only endpoint.</summary>
/// <remarks>
/// The writer is the waiting thread itself (register, unregister); the reader is the dispatch path of Inspect.
/// It does not introduce a public thread identity; it is used only for internal resolution from `CaptureContextToken.CapturingThreadId`.
/// The same thread never waits twice at once (a blocked thread cannot reach a new Wait, and for Inspect reentrancy
/// Observation Suppression turns the decision into no wait).
/// </remarks>
internal sealed class WaitPointInspectEndpointRegistry
{
    private readonly ConcurrentDictionary<int, WaitPointInspectEndpoint> _endpointsByThread =
        new ConcurrentDictionary<int, WaitPointInspectEndpoint>();

    public void Register(int threadId, WaitPointInspectEndpoint endpoint)
        => _endpointsByThread[threadId] = endpoint;

    /// <summary>Unregisters only the endpoint that it registered itself (defensive; normally the same instance).</summary>
    public void Unregister(int threadId, WaitPointInspectEndpoint endpoint)
        => ((ICollection<KeyValuePair<int, WaitPointInspectEndpoint>>)_endpointsByThread)
            .Remove(new KeyValuePair<int, WaitPointInspectEndpoint>(threadId, endpoint));

    public bool TryGet(int threadId, out WaitPointInspectEndpoint endpoint)
        => _endpointsByThread.TryGetValue(threadId, out endpoint!);
}
