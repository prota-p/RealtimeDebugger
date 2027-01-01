using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The rule that decides the next statement of the Focus from a click in Code (ui/overview.md「文単位の表示と選択」).</summary>
internal static class CodeSelection
{
    /// <param name="statementChain">The statements at the clicked position, ordered from innermost to outermost.</param>
    /// <param name="statementStarts">The index of starts. Statements with the same start (such as a record's get and init) are passed in one step.</param>
    /// <returns>The statement to select next (the representative of the step = the innermost statement of the chain at that start). Null when clicked outside any statement (the Focus is not changed).</returns>
    public static int? NextOnClick(IReadOnlyList<int> statementChain, int? currentStatementId, StatementStarts statementStarts)
    {
        if (statementChain.Count == 0)
        {
            return null;
        }

        // Group the chain into steps per start (the representative of a step is the first statement seen = the innermost at that start).
        var steps = new List<int>(statementChain.Count);
        foreach (var statementId in statementChain)
        {
            if (!steps.Exists(step => statementStarts.AreSameStart(step, statementId)))
            {
                steps.Add(statementId);
            }
        }

        // If the start of the currently selected statement is among the steps at this position, go one step outward. After the outermost, return to the innermost.
        if (currentStatementId is { } current)
        {
            for (var i = 0; i < steps.Count; i++)
            {
                if (statementStarts.AreSameStart(steps[i], current))
                {
                    return steps[(i + 1) % steps.Count];
                }
            }
        }

        return steps[0];
    }
}
