using RealtimeDebugger.Protocol.Messages;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Messaging;

/// <summary>Sending side for outbound messages to the Observation Channel. Does not have the connection lifecycle.</summary>
/// <remarks>
/// The implementation is <see cref="WebSocketObservationChannel"/>. An abstraction that extracts only the ability to send, so that application services that use sending
/// do not also see the connection management and handler registration of the channel.
/// Tests replace only this side and observe "the responses actually sent".
/// </remarks>
internal interface IObservationMessageSender
{
    Task SendAsync(IProtocolMessage message, CancellationToken ct = default);
}
