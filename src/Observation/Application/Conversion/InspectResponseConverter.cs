using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Protocol.Messages;
using ProtocolInspectResponseStatus = RealtimeDebugger.Protocol.Messages.InspectResponseStatus;
using PublicInspectResponseStatus = RealtimeDebugger.Observation.Public.Inspect.InspectResponseStatus;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <summary>Converts the Protocol <see cref="InspectResponseMessage"/> to the Public model. What was named (run id + BuildId, and ProjectStableKey as the name the project is called by) is not on the wire, so the values resolved at request time are received and copied.</summary>
internal static class InspectResponseConverter
{
    public static InspectResponse Convert(InspectResponseMessage message, Guid runId, Guid buildId, string? projectStableKey)
    {
        return new InspectResponse(
            message.RequestId,
            runId,
            buildId,
            projectStableKey,
            message.StatementId,
            message.Expression,
            ConvertStatus(message.Status),
            message.CompilationResult == null
                ? null
                : TraceValueExpressionCompilationResultConverter.Convert(message.CompilationResult),
            message.ErrorSummary,
            message.Result == null ? null : VariableNodeConverter.ConvertVariableNode(message.Result),
            message.Extent == null
                ? null
                : new Public.Inspect.TraceValueExtent(
                    message.Extent.HasDepth ? message.Extent.Depth : null,
                    message.Extent.HasElements ? message.Extent.Elements : null,
                    message.Extent.HasChars ? message.Extent.Chars : null),
            message.HasElapsedNanos ? Math.Max(message.ElapsedNanos, 0) / 1000 : null);
    }

    private static PublicInspectResponseStatus ConvertStatus(ProtocolInspectResponseStatus status)
    {
        return status switch
        {
            ProtocolInspectResponseStatus.Unspecified => PublicInspectResponseStatus.Unspecified,
            ProtocolInspectResponseStatus.Success => PublicInspectResponseStatus.Success,
            ProtocolInspectResponseStatus.ProjectRuntimeNotFound => PublicInspectResponseStatus.ProjectRuntimeNotFound,
            ProtocolInspectResponseStatus.CacheMiss => PublicInspectResponseStatus.CacheMiss,
            ProtocolInspectResponseStatus.Error => PublicInspectResponseStatus.Error,
            ProtocolInspectResponseStatus.EvaluationTimedOut => PublicInspectResponseStatus.EvaluationTimedOut,
            ProtocolInspectResponseStatus.EvaluationBusy => PublicInspectResponseStatus.EvaluationBusy,
            _ => PublicInspectResponseStatus.Unspecified
        };
    }
}
