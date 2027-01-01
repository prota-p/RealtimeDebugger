using Microsoft.Extensions.Logging;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Operations;

/// <summary>Execution of operations on facts (values, trace events). `Add to watch` connects a value to intent (added through the same entry from Values, Trace Log, and Code).</summary>
internal sealed partial class ObjectOperations
{
    /// <summary>
    /// States a statement as an operation target (menus opened from a fact row use it as the place to add to and for the statement menu). If the current set has a row that points to the same Statement Start, that row is the one rewritten.
    /// null for a project without a key (configuration cannot name it). If the statement is not in the Map, the place is null (go and copy are not possible).
    /// </summary>
    public StatementOperationTarget? StatementTargetOf(RunProjectState project, Guid runId, int statementId)
    {
        var map = project.InstrumentationMap;
        var key = map.ProjectStableKey;
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        if ((uint)statementId >= (uint)map.StatementMappings.Count)
        {
            return new StatementOperationTarget(key, statementId, statementId, null);
        }

        var statement = map.StatementMappings[statementId];
        var place = (uint)statement.FileId < (uint)map.FileMappings.Count
            ? new StatementPlace(runId, project.BuildId, statement.FileId, map.FileMappings[statement.FileId].FileRelativePath, statement.Span.StartLine)
            : null;
        var rows = GutterIntent.Of(store.ObservationConfiguration.Snapshot.Accepted, key).RowsByStatement;
        return new StatementOperationTarget(key, statementId, GutterToggle.RowStatement(statementId, project.StatementStarts, rows), place);
    }

    private Task RunOnValueAsync(ValueOperationTarget target, OperationKind kind, RequestOrigin origin)
    {
        switch (kind)
        {
            case OperationKind.ViewText when target.Text is { } text:
                return ViewTextAsync(target, text, origin);

            case OperationKind.InspectLastElements when target.Queries is { } queries:
                Close();
                return queries.Inspect(queries.Last, true);

            case OperationKind.InspectCount when target.Queries is { Count: { } count } queries:
                Close();
                return queries.Inspect(count, false);

            case OperationKind.AddValueToWatch when target is { Statement: { } statement, Expression: { } expression }:
                return AddToWatchAsync(origin, statement, expression);

            case OperationKind.CopyValue:
                Close();
                return CopyAsync(target.Value);

            case OperationKind.CopyValueExpression when target.Expression is { } expression:
                Close();
                return CopyAsync(expression);

            default:
                Close();
                return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Opens the full-text dialog. For a value that is not cut, shows the held text. For a value that is cut and can be read now, reads the full text after opening and replaces it with the text read (with the mark of a value read now, and the time).
    /// For a value that is cut and cannot be read, and when reading failed, shows the held text with the reason. If the dialog is closed before reading finishes, the result is discarded.
    /// </summary>
    private async Task ViewTextAsync(ValueOperationTarget target, ValueText value, RequestOrigin origin)
    {
        var isCut = ValueTextCut.IsCut(value.Held, value.OriginalLength);
        var held = new ValueTextView(ValueTextCut.Body(value.Held, isCut), value.OriginalLength, isCut, IsReading: false, ReadAt: null, Note: null);
        if (!isCut || value.ReadFull is not { } readFull)
        {
            Show(new TextViewSurface(target, isCut ? held with { Note = new ValueTextCannotRead() } : held, origin));
            return;
        }

        var reading = new TextViewSurface(target, held with { IsReading = true }, origin);
        Show(reading);
        ValueTextRead read;
        ValueTextNote? threw = null;
        try
        {
            read = await readFull();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Reading the full text failed: Expression={Expression}", target.Expression);
            read = new ValueTextRead(null, null, DateTimeOffset.MinValue, null);
            threw = new ValueTextReadThrew(ex.Message);
        }

        if (!ReferenceEquals(Surface, reading))
        {
            return;
        }

        if (read.Text is not { } full)
        {
            Show(new TextViewSurface(target, held with { Note = threw ?? (read.Problem is { } problem ? new ValueTextReadProblem(problem) : null) }, origin));
            return;
        }

        var fullIsCut = ValueTextCut.IsCut(full, read.OriginalLength);
        Show(new TextViewSurface(target, new ValueTextView(ValueTextCut.Body(full, fullIsCut), read.OriginalLength, fullIsCut, IsReading: false, read.ReadAt, Note: null), origin));
    }

    private Task RunOnEventAsync(EventOperationTarget target, OperationKind kind)
    {
        Close();
        return kind == OperationKind.CopyRow ? CopyAsync(target.RowText) : Task.CompletedTask;
    }

    // Adds the expression to the row of that statement in the current set (if there is no row, it is created together; 1 operation). If the same expression is already recorded, no request is made and the notice bar of the requesting pane says so.
    // Even if it was added between opening the menu and clicking, the rewrite applies to the current row, so the expression does not become two (RowEdits.AddExpression).
    private Task AddToWatchAsync(RequestOrigin origin, StatementOperationTarget statement, string expression)
    {
        // The menu shows the item only when the form may be saved. In case the row changed after opening, reject here too with the same decision.
        if (!WatchExpressionPromotion.CanSave(expression, RowOf(statement)))
        {
            Close();
            problems.Report(origin, RequestProblem.WatchExpressionNotSavable);
            return Task.CompletedTask;
        }

        if (WatchExpressionPromotion.IsDuplicate(expression, RowOf(statement)))
        {
            Close();
            problems.Report(origin, RequestProblem.WatchExpressionDuplicate);
            return Task.CompletedTask;
        }

        return EditAsync(origin, statement, current => RowEdits.AddExpression(current, statement.ProjectStableKey, statement.RowStatementId, expression));
    }
}
