using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Compiled Watch Expressions placed on one statement (in the order placed), and the extent of each expression. Never changed after creation.</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class StatementWatchExpressions
{
    public StatementWatchExpressions(CompiledTraceValueExpression[] evaluators, TraceValueExtent[] extents)
    {
        Evaluators = evaluators;
        for (var i = 0; i < evaluators.Length; i++)
        {
            if (!extents[i].IsSummaryOnly)
            {
                // Even an expression that is the variable itself copies its own tree
                Extents ??= extents;
                continue;
            }

            if (evaluators[i].LocalIndex != CompiledTraceValueExpression.NotALocal)
            {
                LocalIndexes ??= NewAllNotALocal(evaluators.Length);
                LocalIndexes[i] = evaluators[i].LocalIndex;
            }
        }
    }

    public CompiledTraceValueExpression[] Evaluators { get; }

    /// <summary>Extent of each expression (in the same order as <see cref="Evaluators"/>). null if every expression is summary only.</summary>
    public TraceValueExtent[]? Extents { get; }

    /// <summary>
    /// <see cref="CompiledTraceValueExpression.LocalIndex"/> of each expression (in the same order as <see cref="Evaluators"/>). null if no expression points to a Locals node (a Locals variable itself, with the default extent).
    /// </summary>
    /// <remarks>The record of a hit points to this array as is (not allocated per hit).</remarks>
    public int[]? LocalIndexes { get; }

    private static int[] NewAllNotALocal(int length)
    {
        var indexes = new int[length];
        for (var i = 0; i < length; i++)
        {
            indexes[i] = CompiledTraceValueExpression.NotALocal;
        }

        return indexes;
    }
}
