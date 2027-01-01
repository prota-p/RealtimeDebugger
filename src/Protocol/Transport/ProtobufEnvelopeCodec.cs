using Google.Protobuf;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace RealtimeDebugger.Protocol.Transport;

/// <summary>IEnvelopeCodec implementation that uses the Protocol Buffers Envelope as the wire format.</summary>
/// <remarks>
/// Maps by the convention between Envelope oneof names and Message type names, which avoids handwritten branches when a new message is added.
/// Knowledge of the Envelope type and the Google.Protobuf API is confined to this class.
/// </remarks>
public sealed class ProtobufEnvelopeCodec : IEnvelopeCodec
{
    private static readonly Lazy<Dictionary<Type, PropertyInfo>> _messageTypeToEnvelopeProperty
        = new Lazy<Dictionary<Type, PropertyInfo>>(BuildMessageTypeMap);

    private static readonly Lazy<Dictionary<int, PropertyInfo>> _payloadCaseToEnvelopeProperty
        = new Lazy<Dictionary<int, PropertyInfo>>(BuildPayloadCaseMap);

    public byte[] Encode(IProtocolMessage message) => ToEnvelope(message).ToByteArray();

    public IProtocolMessage? Decode(ReadOnlySpan<byte> data)
    {
        var envelope = Envelope.Parser.ParseFrom(data);

        var payloadCase = (int)envelope.PayloadCase;

        if (payloadCase == 0)
            return null;

        if (!_payloadCaseToEnvelopeProperty.Value.TryGetValue(payloadCase, out var property))
        {
            return null;
        }

        var payload = property.GetValue(envelope);
        if (payload == null)
            return null;

        if (!(payload is IProtocolMessage message))
        {
            throw new InvalidOperationException(
                $"Envelope payload type {payload.GetType().Name} does not implement IProtocolMessage. " +
                "Add the marker via a partial class in Messages.Partial.cs.");
        }

        return message;
    }

    public void EnsureEncodable(IProtocolMessage message)
    {
        if (message == null)
            throw new ArgumentNullException(nameof(message));

        var messageType = message.GetType();

        if (!_messageTypeToEnvelopeProperty.Value.ContainsKey(messageType))
        {
            throw new InvalidOperationException(
                $"Unknown message type: {messageType.Name}. " +
                "Ensure the message is defined in Envelope with a matching property name. " +
                $"Expected Envelope property name pattern: '{GetExpectedPropertyName(messageType)}'");
        }
    }

    private static Envelope ToEnvelope(IProtocolMessage message)
    {
        if (message == null)
            throw new ArgumentNullException(nameof(message));

        var messageType = message.GetType();

        if (!_messageTypeToEnvelopeProperty.Value.TryGetValue(messageType, out var property))
        {
            throw new InvalidOperationException(
                $"Unknown message type: {messageType.Name}. " +
                "Ensure the message is defined in Envelope with a matching property name. " +
                $"Expected Envelope property name pattern: '{GetExpectedPropertyName(messageType)}'");
        }

        var envelope = new Envelope();
        property.SetValue(envelope, message);
        return envelope;
    }

    private static Dictionary<Type, PropertyInfo> BuildMessageTypeMap()
    {
        var map = new Dictionary<Type, PropertyInfo>();
        var envelopeType = typeof(Envelope);

        var properties = envelopeType.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (var property in properties)
        {
            var propertyType = property.PropertyType;
            if (typeof(IMessage).IsAssignableFrom(propertyType) &&
                propertyType != typeof(IMessage) &&
                property.CanRead &&
                property.CanWrite)
            {
                map[propertyType] = property;
            }
        }

        return map;
    }

    private static Dictionary<int, PropertyInfo> BuildPayloadCaseMap()
    {
        var map = new Dictionary<int, PropertyInfo>();
        var envelopeType = typeof(Envelope);

        var payloadCaseType = envelopeType.GetNestedType("PayloadOneofCase");
        if (payloadCaseType == null || !payloadCaseType.IsEnum)
            return map;

        var caseValues = Enum.GetValues(payloadCaseType);

        foreach (var caseValue in caseValues)
        {
            var caseName = Enum.GetName(payloadCaseType, caseValue);
            var caseIntValue = (int)caseValue;

            if (caseName == "None" || caseIntValue == 0)
                continue;

            var property = envelopeType.GetProperty(caseName, BindingFlags.Public | BindingFlags.Instance);

            if (property != null &&
                typeof(IMessage).IsAssignableFrom(property.PropertyType) &&
                property.CanRead)
            {
                map[caseIntValue] = property;
            }
        }

        return map;
    }

    private static string GetExpectedPropertyName(Type messageType)
    {
        var typeName = messageType.Name;
        if (typeName.EndsWith("Message"))
        {
            return typeName.Substring(0, typeName.Length - "Message".Length);
        }
        return typeName;
    }
}
