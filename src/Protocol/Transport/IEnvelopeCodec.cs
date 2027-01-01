using System;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Protocol.Transport;

/// <summary>Abstracts the conversion between Protocol Messages and the wire format, in both directions.</summary>
/// <remarks>
/// A boundary that confines the implementation details of the wire format (currently the Protocol Buffers Envelope) to the Protocol project,
/// so that a future replacement with a custom codec is work inside Protocol only.
/// </remarks>
public interface IEnvelopeCodec
{
    /// <summary>Converts message to bytes in the wire format. Throws for an unknown type.</summary>
    byte[] Encode(IProtocolMessage message);

    /// <summary>Restores a message from the wire format. Returns null for an unknown payload (skipped for forward compatibility).</summary>
    IProtocolMessage? Decode(ReadOnlySpan<byte> data);

    /// <summary>For early validation at enqueue time. Throws for an unknown type.</summary>
    void EnsureEncodable(IProtocolMessage message);
}
