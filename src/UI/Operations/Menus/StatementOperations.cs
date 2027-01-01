using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Operations.Menus;

/// <summary>
/// Menu of operations per target. From the row in the current set (what is placed), lists only the items possible now in the order go → add → edit → on/off → copy → remove.
/// The statement menu lists the sections of the statement itself and of what is placed on it. The contents of a section are built by the same function as that target's own menu.
/// </summary>
internal static class StatementOperations
{
    /// <summary>The menu of a target (a sequence of sections). Empty if there are no items at all.</summary>
    /// <param name="row">Row in the current set for the target statement. null if there is none.</param>
    /// <param name="origin">Where the menu was opened (`Show in Code` is not shown in Code).</param>
    public static IReadOnlyList<OperationSection> Menu(OperationTarget target, ObservationSetRow? row, RequestOrigin origin) => target switch
    {
        StatementOperationTarget statement => Sections(statement, row, origin),
        TracepointOperationTarget tracepoint => Single(tracepoint, Tracepoint(row)),
        WaitpointOperationTarget waitpoint => Single(waitpoint, Waitpoint(row)),
        NoteOperationTarget note => Single(note, Note(row)),
        ExpressionOperationTarget expression => Single(expression, Expression(row, expression.Expression)),
        _ => [],
    };

    /// <summary>Items of the statement itself (the statement section) and of the note. Items for the value recording and the wait belong to their own sections.</summary>
    /// <param name="hasPlace">Whether the location exists in the focused run (if not, go and copy are not shown).</param>
    public static IReadOnlyList<OperationItem> For(ObservationSetRow? row, RequestOrigin origin, bool hasPlace)
    {
        var items = new List<OperationItem>(8);
        if (hasPlace && origin != RequestOrigin.Code)
        {
            items.Add(new(OperationKind.ShowInCode, OperationGroup.Go));
        }

        if (hasPlace)
        {
            items.Add(new(OperationKind.FilterTraceLogHere, OperationGroup.Go));
        }

        if (row?.Trace is null)
        {
            items.Add(new(OperationKind.AddTracepoint, OperationGroup.Add));

            // A value recording that does not exist yet cannot have a section, so the entry for choosing an expression is in the statement section (adding an expression also places the value recording).
            items.Add(new(OperationKind.Watch, OperationGroup.Add));
        }

        if (row?.Wait is null)
        {
            items.Add(new(OperationKind.AddWaitpoint, OperationGroup.Add));
        }

        if (!HasNote(row))
        {
            items.Add(new(OperationKind.AddNote, OperationGroup.Add));
        }

        // A note is an annotation to the statement, so it has no section and goes into the statement section (not shown as parallel to the value recording and the wait).
        var note = Note(row);
        items.AddRange(note.Where(item => item.Group == OperationGroup.Edit));

        if (hasPlace)
        {
            items.Add(new(OperationKind.CopyLocation, OperationGroup.Copy));
        }

        items.AddRange(note.Where(item => item.Group == OperationGroup.Remove));
        return items;
    }

    /// <summary>Items of the value recording. Empty if there is no value recording.</summary>
    public static IReadOnlyList<OperationItem> Tracepoint(ObservationSetRow? row) => row?.Trace is { } trace
        ?
        [
            new(OperationKind.Watch, OperationGroup.Add),
            new(trace.RecordLocals ? OperationKind.SkipLocals : OperationKind.RecordLocals, OperationGroup.Toggle),
            new(trace.Enabled ? OperationKind.TurnTracepointOff : OperationKind.TurnTracepointOn, OperationGroup.Toggle),
            new(OperationKind.RemoveTracepoint, OperationGroup.Remove, IsDanger: trace.Expressions.Count > 0),
        ]
        : [];

    /// <summary>Items of the wait. Empty if there is no wait.</summary>
    public static IReadOnlyList<OperationItem> Waitpoint(ObservationSetRow? row) => row?.Wait is not null
        ? [new(OperationKind.WaitLength, OperationGroup.Edit), new(OperationKind.RemoveWaitpoint, OperationGroup.Remove)]
        : [];

    /// <summary>Items of the note (in the right-click menu of the note, and inside the statement section). Empty if there is no note.</summary>
    public static IReadOnlyList<OperationItem> Note(ObservationSetRow? row) => HasNote(row)
        ? [new(OperationKind.EditNote, OperationGroup.Edit), new(OperationKind.RemoveNote, OperationGroup.Remove)]
        : [];

    /// <summary>Items of an expression. Empty if the row does not have the expression.</summary>
    public static IReadOnlyList<OperationItem> Expression(ObservationSetRow? row, string expression) => row is not null && row.Expressions.Contains(expression, StringComparer.Ordinal)
        ? [
            new(OperationKind.EditExpression, OperationGroup.Edit),
            new(OperationKind.ExpressionExtent, OperationGroup.Edit),
            new(OperationKind.CopyExpression, OperationGroup.Copy),
            new(OperationKind.RemoveExpression, OperationGroup.Remove),
        ]
        : [];

    // Statement → value recording → wait → `Remove all from this statement`. Only the sections of what exists. Expressions grow in number, so they get no section (they are operated where they appear).
    private static IReadOnlyList<OperationSection> Sections(StatementOperationTarget statement, ObservationSetRow? row, RequestOrigin origin)
    {
        var sections = new List<OperationSection>(4);
        Add(sections, statement, For(row, origin, statement.Place is not null));
        Add(sections, new TracepointOperationTarget(statement), Tracepoint(row));
        Add(sections, new WaitpointOperationTarget(statement), Waitpoint(row));

        // Only when 2 or more kinds are placed (with 1 kind, it is the same as the item that removes that one).
        if (row is not null && (row.Trace is null ? 0 : 1) + (row.Wait is null ? 0 : 1) + (HasNote(row) ? 1 : 0) > 1)
        {
            sections.Add(new(statement, [new(OperationKind.RemoveAllFromStatement, OperationGroup.Remove, IsDanger: row.Expressions.Count > 0)], Headed: false));
        }

        return sections;
    }

    private static void Add(List<OperationSection> sections, OperationTarget target, IReadOnlyList<OperationItem> items)
    {
        if (items.Count > 0)
        {
            sections.Add(new(target, items));
        }
    }

    private static IReadOnlyList<OperationSection> Single(OperationTarget target, IReadOnlyList<OperationItem> items) =>
        items.Count == 0 ? [] : [new(target, items)];

    private static bool HasNote(ObservationSetRow? row) => !string.IsNullOrEmpty(row?.Note);
}
