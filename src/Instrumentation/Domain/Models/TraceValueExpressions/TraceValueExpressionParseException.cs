using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>Failure to parse or bind an expression. The message includes the position of the failure (1-based column) and the reason, and Status indicates the kind of rejection.</summary>
[DomainRole(DomainRole.DomainException)]
internal sealed class TraceValueExpressionParseException : Exception
{
    public TraceValueExpressionParseException(
        string reason,
        int position,
        TraceValueExpressionCompilationStatus status = TraceValueExpressionCompilationStatus.ParseError)
        : base($"{reason} (at column {position + 1})")
    {
        Position = position;
        Status = status;
    }

    /// <summary>Position of the failure (0-based index in the expression string).</summary>
    public int Position { get; }

    /// <summary>Kind of rejection. One of ParseError / UnknownVariable / TypeUnresolved.</summary>
    public TraceValueExpressionCompilationStatus Status { get; }
}
