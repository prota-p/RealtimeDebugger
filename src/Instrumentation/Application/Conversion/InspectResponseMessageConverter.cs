using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the Domain <see cref="TraceValueInspectionResult"/> to the Protocol <see cref="InspectResponseMessage"/>.</summary>
internal static class InspectResponseMessageConverter
{
    public static InspectResponseMessage Convert(InspectRequestMessage request, TraceValueInspectionResult result, long elapsedNanos)
    {
        var response = CreateRequestEcho(request);
        response.Status = ConvertStatus(result.Status);
        response.ErrorSummary = result.ErrorSummary;
        if (result.CompilationResult != null)
        {
            response.CompilationResult = TraceValueExpressionCompilationResultMessageConverter.Convert(result.CompilationResult);
        }
        if (result.Result.HasValue)
        {
            response.Result = TraceValueNodeMessageConverter.ConvertVariableNode(result.Result.Value);
            response.ElapsedNanos = elapsedNanos;
        }
        if (result.UsedExtent.HasValue)
        {
            response.Extent = TraceValueExtentMessageConverter.Convert(result.UsedExtent.Value);
        }
        return response;
    }

    /// <summary>Turns a failure that did not reach the expansion (such as a missing target project) into a response message.</summary>
    public static InspectResponseMessage CreateFailure(InspectRequestMessage request, InspectResponseStatus status, string errorSummary)
    {
        var response = CreateRequestEcho(request);
        response.Status = status;
        response.ErrorSummary = errorSummary;
        return response;
    }

    private static InspectResponseMessage CreateRequestEcho(InspectRequestMessage request)
    {
        return new InspectResponseMessage
        {
            RequestId = request.RequestId,
            BuildId = request.BuildId,
            StatementId = request.StatementId,
            Expression = request.Expression
        };
    }

    private static InspectResponseStatus ConvertStatus(TraceValueInspectionStatus status)
    {
        switch (status)
        {
            case TraceValueInspectionStatus.Success:
                return InspectResponseStatus.Success;
            case TraceValueInspectionStatus.CacheMiss:
                return InspectResponseStatus.CacheMiss;
            case TraceValueInspectionStatus.Error:
                return InspectResponseStatus.Error;
            default:
                return InspectResponseStatus.Unspecified;
        }
    }
}
