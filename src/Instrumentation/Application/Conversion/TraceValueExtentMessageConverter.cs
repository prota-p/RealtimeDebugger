using DomainExtent = RealtimeDebugger.Instrumentation.Domain.Models.TraceValues.TraceValueExtent;
using ProtocolExtent = RealtimeDebugger.Protocol.Messages.TraceValueExtent;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

internal static class TraceValueExtentMessageConverter
{
    /// <summary>Converts the extent of an Inspect request to the Domain form, filling missing numbers with the Inspect defaults. If there is no message, everything is the default.</summary>
    public static DomainExtent ForInspect(ProtocolExtent? message)
    {
        if (message == null)
        {
            return DomainExtent.InspectDefault;
        }

        return DomainExtent.ForInspect(
            message.HasDepth ? message.Depth : (int?)null,
            message.HasElements ? message.Elements : (int?)null,
            message.HasChars ? message.Chars : (int?)null);
    }

    /// <summary>Converts the extent of a Watch Expression to the Domain form, filling missing numbers with the defaults (summary only).</summary>
    public static DomainExtent ForWatch(ProtocolExtent? message)
    {
        if (message == null)
        {
            return DomainExtent.WatchDefault;
        }

        return DomainExtent.ForWatch(
            message.HasDepth ? message.Depth : (int?)null,
            message.HasElements ? message.Elements : (int?)null,
            message.HasChars ? message.Chars : (int?)null);
    }

    /// <summary>Converts the extent actually used to the message of the response.</summary>
    public static ProtocolExtent Convert(DomainExtent extent)
    {
        var message = new ProtocolExtent { Depth = extent.Depth, Chars = extent.Chars };
        if (extent.Elements.HasValue)
        {
            message.Elements = extent.Elements.Value;
        }

        return message;
    }
}
