using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The rules that turn one operation on the screen into a rewrite of an Observation Set Row (current row → next row. Null means "no row"). Pure functions.</summary>
/// <remarks>
/// The gutter and the slots of Observation Set Rows, Values (add to watch, edit an expression), the Observation Sets list, and the list of operations use the same rules. The rewrite is applied inside the gate of `DebuggerHost`, so no other operation comes between the read and the write.
/// A newly created row has no Statement Anchor (`DebuggerHost` adds it from the connected build).
/// Value recording and wait are "place ⇄ remove", and only value recording has on/off. **A row left with no value recording, no wait, and no note is not kept** (the same after any rule. <see cref="Keep"/>). Turning off does not remove the row.
/// </remarks>
internal static class RowEdits
{
    /// <summary>Place ⇄ remove value recording (the value recording slot of the gutter). If absent, places it as on. If present, removes it whether on or off (its expressions go with it. The wait and the note remain).</summary>
    public static ObservationSetRow? ToggleTrace(ObservationSetRow? row, string projectStableKey, int statementId)
        => row is { Trace: not null } ? RemoveTrace(row) : StartTrace(row, projectStableKey, statementId);

    /// <summary>Removes value recording (its expressions go with it. The wait and the note remain). When removing value recording with expressions from the gutter, this is requested after confirmation (even if the row changes during the confirmation, it is not placed again).</summary>
    public static ObservationSetRow? RemoveTrace(ObservationSetRow? row)
        => row is null ? null : Keep(row with { Trace = null });

    /// <summary>Turns value recording on/off (the expressions remain). Changes nothing if there is no value recording.</summary>
    public static ObservationSetRow? ToggleTraceEnabled(ObservationSetRow? row)
        => row is { Trace: { } trace } ? row with { Trace = trace with { Enabled = !trace.Enabled } } : row;

    /// <summary>Whether to capture Locals (the expressions and on/off remain). Changes nothing if there is no value recording.</summary>
    public static ObservationSetRow? SetRecordLocals(ObservationSetRow? row, bool recordLocals)
        => row is { Trace: { } trace } ? row with { Trace = trace with { RecordLocals = recordLocals } } : row;

    /// <summary>Records values (creates the row if absent, and places value recording if absent. If off, turns it back on).</summary>
    public static ObservationSetRow StartTrace(ObservationSetRow? row, string projectStableKey, int statementId)
    {
        var current = row ?? NewRow(projectStableKey, statementId);
        return current with { Trace = (current.Trace ?? TraceIntent.On) with { Enabled = true } };
    }

    /// <summary>The length a wait gets when it is placed, from every entry. Finite, so that placing one never holds the app until a person releases it.</summary>
    public static readonly TimeSpan InitialWait = TimeSpan.FromMilliseconds(500);

    /// <summary>Place ⇄ remove a wait (the wait slot of the gutter). If absent, places it with <see cref="InitialWait"/>; if present, removes it.</summary>
    public static ObservationSetRow? ToggleWait(ObservationSetRow? row, string projectStableKey, int statementId)
        => row is { Wait: not null } ? RemoveWait(row) : SetWait(row, projectStableKey, statementId, InitialWait);

    /// <summary>Places the length of the wait (if there is no row, creates a row that does not record values).</summary>
    public static ObservationSetRow SetWait(ObservationSetRow? row, string projectStableKey, int statementId, TimeSpan wait)
        => (row ?? NewRow(projectStableKey, statementId)) with { Wait = wait };

    /// <summary>Removes the wait (the waiting threads resume).</summary>
    public static ObservationSetRow? RemoveWait(ObservationSetRow? row)
        => row is null ? null : Keep(row with { Wait = null });

    /// <summary>Adds an expression (creates the row if absent and also turns value recording on, because expressions are carried on hits). Does not change if the same expression exists.</summary>
    public static ObservationSetRow AddExpression(ObservationSetRow? row, string projectStableKey, int statementId, string expression)
    {
        var current = StartTrace(row, projectStableKey, statementId);
        return current.Expressions.Contains(expression, StringComparer.Ordinal)
            ? current
            : WithWatchExpressions(current, [.. current.Trace!.WatchExpressions, new WatchExpression(expression)]);
    }

    /// <summary>Removes an expression (value recording remains. The extents of the other expressions are not changed).</summary>
    public static ObservationSetRow? RemoveExpression(ObservationSetRow? row, string expression)
        => row is not { Trace: { } trace } ? row : WithWatchExpressions(row, [.. trace.WatchExpressions.Where(existing => !IsExpression(existing, expression))]);

    /// <summary>Places a note (leading and trailing whitespace is dropped). If empty, deletes the note, and a row left with nothing is not kept.</summary>
    public static ObservationSetRow? SetNote(ObservationSetRow? row, string? note)
        => row is null ? null : Keep(row with { Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim() });

    /// <summary>Places, edits, or deletes a note (from the list of operations. If there is no row, creates a row with only the note. If empty, the same as <see cref="SetNote"/>).</summary>
    public static ObservationSetRow? PutNote(ObservationSetRow? row, string projectStableKey, int statementId, string? note)
        => SetNote(row ?? (string.IsNullOrWhiteSpace(note) ? null : NewRow(projectStableKey, statementId)), note);

    /// <summary>Replaces an expression (keeps its position in the sequence, its extent, and its Step Limit). If the replacement already exists, only removes the original expression (never holds the same expression twice).</summary>
    public static ObservationSetRow? ReplaceExpression(ObservationSetRow? row, string expression, string replacement)
    {
        if (row is not { Trace: { } trace } || !row.Expressions.Contains(expression, StringComparer.Ordinal))
        {
            return row;
        }

        return row.Expressions.Contains(replacement, StringComparer.Ordinal)
            ? RemoveExpression(row, expression)
            : WithWatchExpressions(row, [.. trace.WatchExpressions.Select(existing => IsExpression(existing, expression) ? existing with { Expression = replacement } : existing)]);
    }

    /// <summary>Replaces the extent of an expression (null is the default. Keeps the Step Limit and its position in the sequence). Does not change if the row does not have the expression.</summary>
    public static ObservationSetRow? SetExtent(ObservationSetRow? row, string expression, WatchExpressionExtent extent)
    {
        if (row is not { Trace: { } trace } || !row.Expressions.Contains(expression, StringComparer.Ordinal))
        {
            return row;
        }

        return WithWatchExpressions(row, [.. trace.WatchExpressions.Select(existing => IsExpression(existing, expression)
            ? (existing with { Depth = extent.Depth, Elements = extent.Elements, Chars = extent.Chars }).Normalized()
            : existing)]);
    }

    private static bool IsExpression(WatchExpression watchExpression, string expression) => string.Equals(watchExpression.Expression, expression, StringComparison.Ordinal);

    /// <summary>Value recording holds the expressions. The expressions of a row without value recording are not changed (it cannot hold expressions).</summary>
    private static ObservationSetRow WithWatchExpressions(ObservationSetRow row, IReadOnlyList<WatchExpression> watchExpressions)
        => row.Trace is { } trace ? row with { Trace = trace with { WatchExpressions = watchExpressions } } : row;

    private static ObservationSetRow? Keep(ObservationSetRow row) => row.IsEmpty ? null : row;

    private static ObservationSetRow NewRow(string projectStableKey, int statementId)
        => new(projectStableKey, statementId, Trace: null, Wait: null, Anchor: null);
}
