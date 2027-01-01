using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application.Inspect;

/// <summary>Application port that hands an InspectRequest to the send queue of the peer session. Returns false if the peer is absent (a normal case right after a disconnection).</summary>
internal interface IInspectMessageSender
{
    Task<bool> SendAsync(
        Guid clientId,
        IProtocolMessage message,
        CancellationToken cancellationToken = default);
}
