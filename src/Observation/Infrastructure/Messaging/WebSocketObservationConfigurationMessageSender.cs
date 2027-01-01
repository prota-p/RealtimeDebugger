using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

internal sealed class WebSocketObservationConfigurationMessageSender(WebSocketMessageRouter router) : IObservationConfigurationMessageSender
{
    public Task<bool> SendAsync(
        Guid clientId,
        IProtocolMessage message,
        CancellationToken cancellationToken = default)
        => router.SendToAsync(clientId, message, cancellationToken);
}
