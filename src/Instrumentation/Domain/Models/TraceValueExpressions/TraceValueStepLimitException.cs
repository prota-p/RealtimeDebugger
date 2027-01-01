using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>The evaluation of an expression exceeded the step limit.</summary>
[DomainRole(DomainRole.DomainException)]
internal sealed class TraceValueStepLimitException : Exception
{
    public TraceValueStepLimitException(int limit)
        : base($"The expression walked more than {limit} elements (the step limit). Narrow the sequence, or raise 'steps' on Inspect (up to {TraceValueStepBudget.MaxLimit}).")
    {
        Limit = limit;
    }

    public int Limit { get; }
}
