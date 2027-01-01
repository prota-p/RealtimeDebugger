using RealtimeDebugger.Protocol.Messages;
using PublicExtent = RealtimeDebugger.Observation.Public.Inspect.TraceValueExtent;
using ProtocolExtent = RealtimeDebugger.Protocol.Messages.TraceValueExtent;

namespace RealtimeDebugger.Observation.Application.Conversion;

internal static class InspectRequestMessageConverter
{
    public static InspectRequestMessage Convert(
        string requestId,
        Guid buildId,
        int statementId,
        string expression,
        PublicExtent? extent,
        int? steps = null)
    {
        var message = new InspectRequestMessage
        {
            RequestId = requestId,
            BuildIdGuid = buildId,
            StatementId = statementId,
            Expression = expression
        };

        if (steps is { } stepLimit)
        {
            message.Steps = stepLimit;
        }

        // Do not send omitted numbers (the debuggee fills them with the Inspect defaults; the default for elements varies with the type of the value, so only the debuggee can decide it)
        if (extent != null)
        {
            message.Extent = new ProtocolExtent();
            if (extent.Depth is { } depth)
            {
                message.Extent.Depth = depth;
            }

            if (extent.Elements is { } elements)
            {
                message.Extent.Elements = elements;
            }

            if (extent.Chars is { } chars)
            {
                message.Extent.Chars = chars;
            }
        }

        return message;
    }
}
