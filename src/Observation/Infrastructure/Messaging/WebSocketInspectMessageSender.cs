using RealtimeDebugger.Observation.Application.Inspect;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

internal sealed class WebSocketInspectMessageSender(WebSocketMessageRouter router) : IInspectMessageSender
{
    public Task<bool> SendAsync(
        Guid clientId,
        IProtocolMessage message,
        CancellationToken cancellationToken = default)
        => router.SendToAsync(clientId, message, cancellationToken);
}
