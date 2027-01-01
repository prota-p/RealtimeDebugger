using ProtocolCompilationResult = RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationResult;
using ProtocolCompilationStatus = RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationStatus;
using PublicCompilationResult = RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationResult;
using PublicCompilationStatus = RealtimeDebugger.Observation.Public.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Observation.Application.Conversion;

internal static class TraceValueExpressionCompilationResultConverter
{
    public static PublicCompilationResult Convert(ProtocolCompilationResult result)
    {
        return new PublicCompilationResult(
            result.StatementId,
            result.Expression,
            ConvertStatus(result.Status),
            result.ErrorSummary);
    }

    private static PublicCompilationStatus ConvertStatus(ProtocolCompilationStatus status)
    {
        return status switch
        {
            ProtocolCompilationStatus.Unspecified => PublicCompilationStatus.Unspecified,
            ProtocolCompilationStatus.Accepted => PublicCompilationStatus.Accepted,
            ProtocolCompilationStatus.ParseError => PublicCompilationStatus.ParseError,
            ProtocolCompilationStatus.UnknownVariable => PublicCompilationStatus.UnknownVariable,
            ProtocolCompilationStatus.TypeUnresolved => PublicCompilationStatus.TypeUnresolved,
            ProtocolCompilationStatus.Error => PublicCompilationStatus.Error,
            _ => PublicCompilationStatus.Unspecified
        };
    }
}
