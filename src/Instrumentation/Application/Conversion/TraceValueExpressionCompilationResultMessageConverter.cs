using DomainCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;
using DomainCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;
using ProtocolCompilationResult = RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationResult;
using ProtocolCompilationStatus = RealtimeDebugger.Protocol.Messages.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

internal static class TraceValueExpressionCompilationResultMessageConverter
{
    public static ProtocolCompilationResult Convert(DomainCompilationResult result)
    {
        return new ProtocolCompilationResult
        {
            StatementId = result.StatementId,
            Expression = result.Expression,
            Status = ConvertStatus(result.Status),
            ErrorSummary = result.ErrorSummary
        };
    }

    private static ProtocolCompilationStatus ConvertStatus(DomainCompilationStatus status)
    {
        return status switch
        {
            DomainCompilationStatus.Accepted => ProtocolCompilationStatus.Accepted,
            DomainCompilationStatus.ParseError => ProtocolCompilationStatus.ParseError,
            DomainCompilationStatus.UnknownVariable => ProtocolCompilationStatus.UnknownVariable,
            DomainCompilationStatus.TypeUnresolved => ProtocolCompilationStatus.TypeUnresolved,
            DomainCompilationStatus.Error => ProtocolCompilationStatus.Error,
            _ => ProtocolCompilationStatus.Unspecified
        };
    }
}
