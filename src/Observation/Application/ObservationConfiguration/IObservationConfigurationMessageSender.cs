using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Application port that hands a configuration snapshot to the send queue of the debuggee. Returns false if the peer is absent (a normal case right after a disconnection).</summary>
internal interface IObservationConfigurationMessageSender
{
    Task<bool> SendAsync(
        Guid clientId,
        IProtocolMessage message,
        CancellationToken cancellationToken = default);
}
