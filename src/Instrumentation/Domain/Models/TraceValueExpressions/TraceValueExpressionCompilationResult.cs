using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>Status of the compilation result of a Trace Value Expression. Anything other than Accepted means a per-entry rejection (with a reason).</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum TraceValueExpressionCompilationStatus
{
    Accepted = 0,
    ParseError = 1,
    UnknownVariable = 3,
    TypeUnresolved = 4,
    Error = 5
}

/// <summary>Compilation result for one entry. Holds the compiled evaluator when accepted, and a summary of the reason when rejected.</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class TraceValueExpressionCompilationResult
{
    private TraceValueExpressionCompilationResult(
        int statementId,
        string expression,
        TraceValueExpressionCompilationStatus status,
        string errorSummary,
        CompiledTraceValueExpression? compiled)
    {
        StatementId = statementId;
        Expression = expression;
        Status = status;
        ErrorSummary = errorSummary;
        Compiled = compiled;
    }

    public int StatementId { get; }

    public string Expression { get; }

    public TraceValueExpressionCompilationStatus Status { get; }

    /// <summary>Summary for display when rejected. Empty when accepted.</summary>
    public string ErrorSummary { get; }

    /// <summary>Compiled evaluator when accepted. null when rejected.</summary>
    public CompiledTraceValueExpression? Compiled { get; }

    public bool IsAccepted => Status == TraceValueExpressionCompilationStatus.Accepted;

    public static TraceValueExpressionCompilationResult Accepted(CompiledTraceValueExpression compiled)
    {
        if (compiled == null)
        {
            throw new ArgumentNullException(nameof(compiled));
        }

        return new TraceValueExpressionCompilationResult(
            compiled.StatementId,
            compiled.Expression,
            TraceValueExpressionCompilationStatus.Accepted,
            string.Empty,
            compiled);
    }

    public static TraceValueExpressionCompilationResult Rejected(
        int statementId,
        string expression,
        TraceValueExpressionCompilationStatus status,
        string errorSummary)
    {
        if (status == TraceValueExpressionCompilationStatus.Accepted)
        {
            throw new ArgumentOutOfRangeException(nameof(status), "Rejected result must not use the Accepted status.");
        }

        return new TraceValueExpressionCompilationResult(statementId, expression, status, errorSummary, null);
    }
}
