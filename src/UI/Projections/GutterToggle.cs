using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The rule that decides, from a click on a gutter mark (value recording, wait), "which statement's row to rewrite, and how" (ui/overview.md「文単位の表示と選択」).
/// </summary>
/// <remarks>
/// Only rows of the current set are rewritten, and the next row is decided from the current row (<see cref="RowEdits"/>).
/// Both value recording and wait are "place ⇄ remove". A newly placed wait is only infinite (the flow of a pseudo-breakpoint. A finite length is set in the length popover that appears right after placing).
/// </remarks>
internal static class GutterToggle
{
    /// <summary>Among the statements starting on the clicked line, targets the selected statement if it is one of them, otherwise the first.</summary>
    /// <returns>The target statement. Null if no statement starts on the line (the click does nothing).</returns>
    public static int? TargetStatement(ReadOnlySpan<int> statementsStartingOnLine, int? currentStatementId)
    {
        if (statementsStartingOnLine.Length == 0)
        {
            return null;
        }

        if (currentStatementId is { } current && statementsStartingOnLine.IndexOf(current) >= 0)
        {
            return current;
        }

        return statementsStartingOnLine[0];
    }

    /// <summary>
    /// The statement of the row to rewrite: if the current set has a row pointing to the target's start (the statements starting at the same place), the statement that row names. Otherwise the target statement.
    /// A row applies to all statements at the start of the statement it names, so a second row is never created for the same start (if created, both become Invalid).
    /// </summary>
    public static int RowStatement(int target, StatementStarts statementStarts, IReadOnlyDictionary<int, ObservationSetRow> rowsByStatement)
    {
        if (rowsByStatement.ContainsKey(target))
        {
            return target;
        }

        foreach (var member in statementStarts.Of(target))
        {
            if (rowsByStatement.ContainsKey(member))
            {
                return member;
            }
        }

        return target;
    }

    /// <summary>
    /// Whether to confirm before removing, in the value recording slot: returns the number of expressions only when what is removed has expressions (the expressions written by hand disappear with it).
    /// Null (no confirmation) for the wait slot, and when placing value recording or removing value recording without expressions.
    /// </summary>
    public static int? ExpressionsToConfirm(ObservationConfigurationKind kind, ObservationSetRow? row) =>
        kind == ObservationConfigurationKind.Tracepoint && row is { Trace.Expressions.Count: > 0 and var count } ? count : null;

    /// <summary>
    /// The rewrite of one click. Both the value recording slot and the wait slot are place ⇄ remove.
    /// If a removal of value recording requested without confirmation meets a row with expressions inside the gate (expressions were added before the screen knew), nothing changes (expressions are never deleted silently. The next render leads to the confirmation popover).
    /// </summary>
    public static Func<ObservationSetRow?, ObservationSetRow?> Edit(ObservationConfigurationKind kind, string projectStableKey, int statementId) => kind switch
    {
        ObservationConfigurationKind.Tracepoint => row => row is { Trace.Expressions.Count: > 0 } ? row : RowEdits.ToggleTrace(row, projectStableKey, statementId),
        ObservationConfigurationKind.WaitPoint => row => RowEdits.ToggleWait(row, projectStableKey, statementId),
        // The gutter slots are only value recording and wait. Other kinds are not changed
        _ => row => row,
    };
}
