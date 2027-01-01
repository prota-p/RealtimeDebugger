using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The judgment for "add to Watch" in Values (ui/overview.md「Values の意味論」: the path that turns a question about the past into an investment in future records).
/// </summary>
/// <remarks>
/// Existence is judged by the intent (the row of the destination set) (the same as <see cref="GutterToggle"/>). The add operation itself is <see cref="RowEdits.AddExpression"/>
/// (if there is no row, makes the row as well. One operation, one Revision).
/// </remarks>
internal static class WatchExpressionPromotion
{
    /// <summary>Whether the row of the destination set already records the same expression (if so, the add operation is not requested). The expressions of an off row are not recorded, so they are not duplicates.</summary>
    public static bool IsDuplicate(string expression, ObservationSetRow? row)
        => row is { IsTracing: true } && row.Expressions.Contains(expression, StringComparer.Ordinal);

    /// <summary>
    /// Whether the expression of a value row may be saved to the configuration. Only the traversal shape (<see cref="TraversalExpressionShape"/>), or a shape traversed from an expression already in the destination row.
    /// </summary>
    /// <remarks>
    /// The expression of a value row is built from names sent by the debuggee. A fake debuggee can write calls in a name, so if saved as is,
    /// they run in the real debuggee of the same project. Expressions in the row were written by a person or AI, so an expression traversed further from them (<c>this.GetOrders()[0].Name</c>) can be added.
    /// Expressions a person typed in a field do not go through here (the responsibility of the one who wrote them).
    /// </remarks>
    public static bool CanSave(string expression, ObservationSetRow? row)
    {
        if (TraversalExpressionShape.IsTraversal(expression))
        {
            return true;
        }

        if (row is null)
        {
            return false;
        }

        foreach (var written in row.Expressions)
        {
            // Replace the row's expression with a single variable and check whether it is a traversal shape rooted at it (`((T)expression).M` wrapped in a cast gets the same judgment).
            for (var at = written.Length == 0 ? -1 : expression.IndexOf(written, StringComparison.Ordinal);
                 at >= 0;
                 at = expression.IndexOf(written, at + 1, StringComparison.Ordinal))
            {
                var replaced = string.Concat(expression.AsSpan(0, at), "x", expression.AsSpan(at + written.Length));
                if (TraversalExpressionShape.TryGetRoot(replaced, out var root, out _) && root == at)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
