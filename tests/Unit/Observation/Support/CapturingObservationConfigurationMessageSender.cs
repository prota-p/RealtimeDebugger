using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>A test double of the sending side that records the sent configuration messages in the given list. Always returns that sending succeeded.</summary>
/// <remarks>Tests of a send failure use a dedicated fake, and tests that hold the first send use <see cref="BlockingFirstObservationConfigurationMessageSender"/>.</remarks>
internal sealed class CapturingObservationConfigurationMessageSender(List<IProtocolMessage> messages) : IObservationConfigurationMessageSender
{
    public Task<bool> SendAsync(Guid clientId, IProtocolMessage message, CancellationToken cancellationToken = default)
    {
        messages.Add(message);
        return Task.FromResult(true);
    }
}
