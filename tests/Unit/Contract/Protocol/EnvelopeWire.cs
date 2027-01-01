using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;

namespace RealtimeDebugger.Tests.Unit.Contract.Protocol;

/// <summary>Wraps a message in an Envelope with the product's codec, turns it into bytes, and reads it back (does not go through a connection or the send / receive loops).</summary>
internal static class EnvelopeWire
{
    private static readonly ProtobufEnvelopeCodec Codec = new();

    public static T RoundTrip<T>(T message)
        where T : class, IProtocolMessage
    {
        return Assert.IsType<T>(Codec.Decode(Codec.Encode(message)));
    }
}
