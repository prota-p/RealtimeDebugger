namespace RealtimeDebugger.Protocol.Messages;

/// <summary>Common marker for Protocol Messages that cross the boundary.</summary>
/// <remarks>
/// The transport / queue handles only this abstraction and does not leak types of the serialization implementation (currently Protocol Buffers) to upper layers.
/// Every type carried in the oneof payload of Envelope must implement this (added in Messages.Partial.cs).
/// </remarks>
public interface IProtocolMessage
{
}
