using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Operations.Menus;

/// <summary>
/// Menus of operations on facts (values, trace events). Facts cannot be edited, so there is only go, add, and copy.
/// A trace event happens at a statement, so the statement menu (<see cref="StatementOperations.Menu"/>) follows the section of the trace event.
/// </summary>
internal static class FactOperations
{
    /// <summary>The menu of a value. For the row of an expression in the current set, the section of the value follows the section of the expression (the expression's own menu).</summary>
    /// <param name="row">Row in the current set for the statement where the value was recorded. null if there is none.</param>
    /// <param name="canRequestIntent">Whether intent can be requested (viewing live; it cannot be requested during a Recording).</param>
    public static IReadOnlyList<OperationSection> Value(ValueOperationTarget target, ObservationSetRow? row, bool canRequestIntent)
    {
        if (target is { IsSetExpression: true, Statement: { } statement, Expression: { } expression }
            && StatementOperations.Expression(row, expression) is { Count: > 0 } expressionItems)
        {
            // Copy and add for the expression are in the expression section (as for add, it is already there), so the value section has only viewing the full text and copying the value.
            var expressionSection = new OperationSection(new ExpressionOperationTarget(statement, expression), expressionItems);
            var valueItems = new List<OperationItem>(4);
            AddReadItems(valueItems, target);

            if (target.Value.Length > 0)
            {
                valueItems.Add(new(OperationKind.CopyValue, OperationGroup.Copy));
            }

            return valueItems.Count == 0 ? [expressionSection] : [expressionSection, new(target, valueItems)];
        }

        var items = ValueItems(target, row, canRequestIntent);
        return items.Count == 0 ? [] : [new(target, items)];
    }

    /// <summary>Items of a value: `View text…` (a string value), the 2 that build an expression from a sequence and read it, `Add to watch` (when it can be added), `Copy value`, `Copy expression`.</summary>
    public static IReadOnlyList<OperationItem> ValueItems(ValueOperationTarget target, ObservationSetRow? row, bool canRequestIntent)
    {
        var items = new List<OperationItem>(6);
        AddReadItems(items, target);
        if (CanAddToWatch(target, row, canRequestIntent))
        {
            items.Add(new(OperationKind.AddValueToWatch, OperationGroup.Add));
        }

        if (target.Value.Length > 0)
        {
            items.Add(new(OperationKind.CopyValue, OperationGroup.Copy));
        }

        if (target.Expression is not null)
        {
            items.Add(new(OperationKind.CopyValueExpression, OperationGroup.Copy));
        }

        return items;
    }

    /// <summary>
    /// The menu of a trace event: the section of the trace event (`Copy row`) + the sections of the statement menu. The statement sections are shown under the same conditions as the statement menu (intent can be requested, and the project has a key).
    /// </summary>
    public static IReadOnlyList<OperationSection> Event(EventOperationTarget target, ObservationSetRow? row, bool canRequestIntent)
    {
        var sections = new List<OperationSection>(5) { new(target, [new(OperationKind.CopyRow, OperationGroup.Copy)]) };
        if (canRequestIntent && target.Statement is { } statement)
        {
            sections.AddRange(StatementOperations.Menu(statement, row, RequestOrigin.TraceLog));
        }

        return sections;
    }

    // Items that go and read: the full text of a string, and the 2 that build an expression from a sequence and read it (the count only for sequences whose count is unknown).
    private static void AddReadItems(List<OperationItem> items, ValueOperationTarget target)
    {
        if (target.Text is not null)
        {
            items.Add(new(OperationKind.ViewText, OperationGroup.Go));
        }

        if (target.Queries is { } queries)
        {
            items.Add(new(OperationKind.InspectLastElements, OperationGroup.Go));
            if (queries.Count is not null)
            {
                items.Add(new(OperationKind.InspectCount, OperationGroup.Go));
            }
        }
    }

    // It can be added when intent can be requested, the value can be added as an expression, and that statement in the current set does not record the expression yet (the same decision as `Watch` in the input of Values).
    // The expression of a value row is built from names sent by the debuggee, so it is shown only when its form may be saved (WatchExpressionPromotion.CanSave).
    private static bool CanAddToWatch(ValueOperationTarget target, ObservationSetRow? row, bool canRequestIntent) =>
        canRequestIntent
        && target is { CanWatch: true, Statement: not null, Expression: { } expression }
        && WatchExpressionPromotion.CanSave(expression, row)
        && !WatchExpressionPromotion.IsDuplicate(expression, row);
}
