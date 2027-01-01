using System;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>One entry requested as a Watch Expression (StatementId + Trace Value Expression + extent + step limit). Input contract of the aggregate method (ApplyWatchExpressionSnapshot).</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct WatchExpressionRequest
{
    public WatchExpressionRequest(int statementId, string expression, TraceValueExtent? extent = null, int steps = TraceValueStepBudget.DefaultLimit)
    {
        StatementId = statementId;
        Expression = expression ?? throw new ArgumentNullException(nameof(expression));
        Extent = extent ?? TraceValueExtent.WatchDefault;
        Steps = steps;
    }

    public int StatementId { get; }

    public string Expression { get; }

    /// <summary>Extent of the value. Summary only if omitted.</summary>
    public TraceValueExtent Extent { get; }

    /// <summary>Step limit (baked into the expression).</summary>
    public int Steps { get; }
}
