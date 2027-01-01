using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>How many steps one evaluation of an expression may walk through the sequences passed to <c>System.Linq.Enumerable</c> (the step limit), and the steps walked so far.</summary>
/// <remarks>One is created per evaluation (the count is not shared with evaluations on other threads). Once exceeded, every further step keeps throwing the same exception.</remarks>
[DomainRole(DomainRole.Entity)]
internal sealed class TraceValueStepBudget
{
    public const int DefaultLimit = 10_000;

    /// <summary>Maximum that can be written as the step limit.</summary>
    public const int MaxLimit = 1_000_000;

    private readonly int _limit;
    private long _steps;

    public TraceValueStepBudget(int limit)
    {
        _limit = limit;
    }

    public void Step() => Add(1);

    /// <summary>Advanced by count steps (when copied in bulk).</summary>
    public void Add(int count)
    {
        _steps += count;
        if (_steps > _limit)
        {
            throw new TraceValueStepLimitException(_limit);
        }
    }
}
