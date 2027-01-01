using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.Operations.Menus;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.UI.Operations;

/// <summary>
/// Where the menus of Object Operations are built and the operations are executed (「操作は対象が持つ」 in coding-standards-ui.md「狭い画面の決まり」). One per Viewpoint (circuit).
/// A pane only states the target and asks for the menu; it holds neither the items nor the assembly of requests. The popover (menu, add, length, confirm) is also held here, only one.
/// </summary>
/// <remarks>
/// A rewrite is requested in the form "decide the next row from the current row" (<see cref="RowEdits"/>). Even if the row changes between opening the menu and clicking, it applies with the meaning of the clicked item.
/// An accepted change comes around back to the screen as a fact, so the result is not held here. The Notice bar states the reason for a rejection.
/// A request that did not get through and an expression that already exists are stated in the notice bar of the requesting pane (for a menu, the pane that opened it) (<see cref="RequestProblems"/>).
/// </remarks>
internal sealed partial class ObjectOperations(
    IObservationState store,
    IDebuggerRequests requests,
    FocusState focus,
    RequestProblems problems,
    IJSRuntime js,
    ILogger<ObjectOperations> logger)
{
    /// <summary>The popover shown now. null if there is none.</summary>
    public OperationSurface? Surface { get; private set; }

    /// <summary>The popover or the rows pending a reply changed (redraw).</summary>
    public event Action? Changed;

    private readonly HashSet<(string ProjectStableKey, int RowStatementId)> _pending = [];

    /// <summary>Whether a reply to a request to this row is pending (the row is dimmed and shows a pending mark).</summary>
    public bool IsPending(string projectStableKey, int rowStatementId) => _pending.Contains((projectStableKey, rowStatementId));

    /// <summary>Asks to narrow Trace Log to this depth (narrowing is a view option of the pane, so the pane receives this and switches it).</summary>
    public event Action<TraceLogPlaceDepth>? TraceLogNarrowRequested;

    /// <summary>Shows the menu of operations on the target at the clicked position. Not shown if there are no items.</summary>
    /// <param name="origin">The pane that opened the menu. Decides which go items are shown and which notice bar states failed requests.</param>
    /// <param name="editInPlace">If the text is shown where the menu was opened and can be edited in an input in place, starts editing and returns true (`Edit…`, `Rename…`). If not passed, it is edited in a nearby popover.</param>
    public void OpenMenu(OperationTarget target, RequestOrigin origin, double x, double y, Func<OperationTarget, OperationKind, bool>? editInPlace = null)
    {
        var accepted = store.ObservationConfiguration.Snapshot.Accepted;
        var sections = target switch
        {
            ObservationSetOperationTarget set => ObservationSetOperations.Menu(set, accepted),
            ScreenshotOperationTarget screenshot => ObservationSetOperations.Screenshot(screenshot, accepted),
            PlaceOperationTarget place => PlaceOperations.Menu(place, accepted, CanRequestIntent),
            ValueOperationTarget value => FactOperations.Value(value, value.Statement is { } statement ? RowOf(statement) : null, CanRequestIntent),
            EventOperationTarget fact => FactOperations.Event(fact, fact.Statement is { } statement ? RowOf(statement) : null, CanRequestIntent),
            _ => StatementOperations.Menu(target, RowOf(StatementOf(target)), origin),
        };
        Show(sections.Count == 0 ? null : new MenuSurface(target, sections, editInPlace, origin, x, y));
    }

    /// <summary>Closes the popover (clicked outside, Esc).</summary>
    public void Close() => Show(null);

    /// <summary>Executes an item. Goes through the same place whether clicked in the menu or invoked by a shortcut (key, gutter mark, row click).</summary>
    /// <param name="target">The target the item acts on (the target of the menu section).</param>
    /// <param name="origin">The requesting pane (from a menu, the pane that opened the menu).</param>
    /// <param name="x">Where to show the follow-up popover (add, length, confirm).</param>
    public Task RunAsync(OperationTarget target, OperationKind kind, RequestOrigin origin, double x, double y) => target switch
    {
        ObservationSetOperationTarget set => RunOnSetAsync(set, kind, origin, x, y),
        ScreenshotOperationTarget screenshot => RunOnScreenshotAsync(screenshot, kind, origin),
        PlaceOperationTarget place => RunOnPlaceAsync(place, kind, origin),
        ValueOperationTarget value => RunOnValueAsync(value, kind, origin),
        EventOperationTarget fact => RunOnEventAsync(fact, kind),
        _ => RunOnStatementAsync(target, kind, origin, x, y),
    };

    // Whether intent can be requested (viewing live; a project in a Recording has no intent).
    private bool CanRequestIntent => focus.Mode == FocusMode.Live;

    private Task RunOnStatementAsync(OperationTarget target, OperationKind kind, RequestOrigin origin, double x, double y)
    {
        var statement = StatementOf(target);
        var row = RowOf(statement);
        switch (kind)
        {
            case OperationKind.ShowInCode:
                Close();
                Select(statement);
                return Task.CompletedTask;

            case OperationKind.FilterTraceLogHere:
                Close();
                Select(statement);
                TraceLogNarrowRequested?.Invoke(TraceLogPlaceDepth.Statement);
                return Task.CompletedTask;

            case OperationKind.CopyLocation:
                Close();
                return statement.Place is { } place ? CopyAsync($"{place.File}:{place.Line}") : Task.CompletedTask;

            case OperationKind.CopyExpression when target is ExpressionOperationTarget expression:
                Close();
                return CopyAsync(expression.Expression);

            case OperationKind.Watch:
                Show(new WatchSurface(target, LocalNamesOf(statement), origin, x, y));
                return Task.CompletedTask;

            case OperationKind.AddNote:
                Show(new TextSurface(target, kind, string.Empty, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.EditNote:
            case OperationKind.EditExpression:
                // Existing text is edited in place if it is shown where the menu was opened (if not, in a nearby popover).
                if ((Surface as MenuSurface)?.EditInPlace is { } editInPlace)
                {
                    Close();
                    // `Edit note…` of a note clicked in the statement section is also passed as a note (where it was opened, it is edited in the note input).
                    if (editInPlace(kind == OperationKind.EditNote ? new NoteOperationTarget(statement) : target, kind))
                    {
                        return Task.CompletedTask;
                    }
                }

                Show(new TextSurface(target, kind, target is ExpressionOperationTarget edited ? edited.Expression : row?.Note ?? string.Empty, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.ExpressionExtent when target is ExpressionOperationTarget extended:
                Show(new ExtentSurface(target, extended.Expression, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.RemoveExpression when target is ExpressionOperationTarget removed:
                return EditAsync(origin, statement, current => RowEdits.RemoveExpression(current, removed.Expression));

            case OperationKind.WaitLength:
                Show(new WaitSurface(target, WaitDraft(row), origin, x, y));
                return Task.CompletedTask;

            case OperationKind.AddWaitpoint:
                // After placing, let the length be chosen next (the same flow as the wait slot of the gutter; if closed, it stays at the initial length).
                return EditAsync(origin, statement, current => current is { Wait: not null } ? current : RowEdits.SetWait(current, statement.ProjectStableKey, statement.RowStatementId, RowEdits.InitialWait), new WaitSurface(target, WaitDraft(row), origin, x, y));

            case OperationKind.AddTracepoint:
            case OperationKind.TurnTracepointOn:
                return EditAsync(origin, statement, current => RowEdits.StartTrace(current, statement.ProjectStableKey, statement.RowStatementId));

            case OperationKind.SkipLocals:
            case OperationKind.RecordLocals:
                return EditAsync(origin, statement, current => RowEdits.SetRecordLocals(current, kind == OperationKind.RecordLocals));

            case OperationKind.TurnTracepointOff:
                return EditAsync(origin, statement, current => current is { Trace.Enabled: true } ? RowEdits.ToggleTraceEnabled(current) : current);

            case OperationKind.RemoveWaitpoint:
                return EditAsync(origin, statement, RowEdits.RemoveWait);

            case OperationKind.RemoveNote:
                return EditAsync(origin, statement, current => RowEdits.SetNote(current, null));

            case OperationKind.RemoveTracepoint when row is { Expressions.Count: > 0 and var count }:
                Show(new ConfirmSurface(target, kind, count, null, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.RemoveTracepoint:
                // If a removal requested without confirmation hits a row that has expressions, change nothing (an expression was added before the screen knew; never silently remove expressions).
                return EditAsync(origin, statement, current => current is { Expressions.Count: > 0 } ? current : RowEdits.RemoveTrace(current));

            case OperationKind.RemoveAllFromStatement when row is { Expressions.Count: > 0 and var count }:
                Show(new ConfirmSurface(target, kind, count, null, origin, x, y));
                return Task.CompletedTask;

            case OperationKind.RemoveAllFromStatement:
                return EditAsync(origin, statement, current => current is { Expressions.Count: > 0 } ? current : null);

            default:
                Close();
                return Task.CompletedTask;
        }
    }

    /// <summary>Committed in the add/edit popover (Enter). Empty text does nothing for an expression and removes a note.</summary>
    public Task CommitTextAsync(string? value)
    {
        if (Surface is not TextSurface surface)
        {
            return Task.CompletedTask;
        }

        var trimmed = value?.Trim() ?? string.Empty;
        if (surface.Target is ObservationSetOperationTarget set)
        {
            return CommitSetTextAsync(set, surface.Kind, surface.Origin, trimmed);
        }

        var statement = StatementOf(surface.Target);
        if (surface is { Kind: OperationKind.EditExpression, Target: ExpressionOperationTarget expression })
        {
            // Empty or unchanged cancels (removing an expression is `Remove`).
            if (trimmed.Length == 0 || string.Equals(trimmed, expression.Expression, StringComparison.Ordinal))
            {
                Close();
                return Task.CompletedTask;
            }

            return EditAsync(surface.Origin, statement, current => RowEdits.ReplaceExpression(current, expression.Expression, trimmed));
        }

        // So that a row with only a note can be made, create the row if there is none and then place the note (if empty, create nothing).
        return EditAsync(surface.Origin, statement, current => RowEdits.PutNote(current, statement.ProjectStableKey, statement.RowStatementId, trimmed));
    }

    /// <summary>Chosen in the length popover (`∞` or the typed milliseconds).</summary>
    public Task ApplyWaitAsync(TimeSpan wait)
    {
        if (Surface is not WaitSurface surface)
        {
            return Task.CompletedTask;
        }

        var statement = StatementOf(surface.Target);
        return EditAsync(surface.Origin, statement, current => RowEdits.SetWait(current, statement.ProjectStableKey, statement.RowStatementId, wait));
    }

    /// <summary>Text typed in the length popover. Unreadable text does nothing (it stays in the input). The debugger's input validation checks the range.</summary>
    public Task ApplyWaitDraftAsync(string? draft) =>
        ObservationSetsProjection.TryParseWait(draft ?? string.Empty, out var wait) ? ApplyWaitAsync(wait) : Task.CompletedTask;

    /// <summary>
    /// The checkbox of one variable of Locals was clicked in the popover for choosing expressions. <paramref name="watched"/> is the state after the click (the opposite of the state visible when clicked).
    /// Removing keeps the value recording; adding also places the value recording as on.
    /// </summary>
    public Task SetWatchLocalAsync(string name, bool watched)
    {
        // The names of Locals come from the debuggee's Map. Anything not in the form of a variable name is not saved as an expression (removing is let through).
        if (watched && !TraversalExpressionShape.IsVariableName(name))
        {
            if (Surface is WatchSurface surface)
            {
                problems.Report(surface.Origin, RequestProblem.WatchExpressionNotSavable);
            }

            return Task.CompletedTask;
        }

        return EditFromWatchAsync((statement, current) => watched
            ? RowEdits.AddExpression(current, statement.ProjectStableKey, statement.RowStatementId, name)
            : RowEdits.RemoveExpression(current, name));
    }

    /// <summary>
    /// Committed in the extent popover (Enter or `Summary only`). Does nothing if an input is unreadable (it stays in the input). The popover stays open (editing can continue).
    /// </summary>
    public Task ApplyExtentAsync(WatchExpressionExtentDraft draft)
    {
        if (Surface is not ExtentSurface surface || !draft.TryRead(out var extent))
        {
            return Task.CompletedTask;
        }

        var statement = StatementOf(surface.Target);
        return _pending.Contains((statement.ProjectStableKey, statement.RowStatementId))
            ? Task.CompletedTask
            : EditAsync(surface.Origin, statement, current => RowEdits.SetExtent(current, surface.Expression, extent), next: surface);
    }

    /// <summary>That expression of that statement in the current set (the initial text and mark of the extent popover). null if there is none.</summary>
    public WatchExpression? WatchExpressionOf(OperationTarget target, string expression) =>
        RowOf(StatementOf(target))?.Trace?.WatchExpressions.FirstOrDefault(watchExpression => string.Equals(watchExpression.Expression, expression, StringComparison.Ordinal));

    /// <summary>An expression that is not a single variable was removed in the popover for choosing expressions (the value recording stays).</summary>
    public Task RemoveWatchExpressionAsync(string expression) =>
        EditFromWatchAsync((_, current) => RowEdits.RemoveExpression(current, expression));

    /// <summary>Adds the expression typed in the input of the popover for choosing expressions (Enter). Empty text does nothing.</summary>
    public Task AddWatchExpressionAsync(string? expression)
    {
        var trimmed = expression?.Trim() ?? string.Empty;
        return trimmed.Length == 0
            ? Task.CompletedTask
            : EditFromWatchAsync((statement, current) => RowEdits.AddExpression(current, statement.ProjectStableKey, statement.RowStatementId, trimmed));
    }

    // A rewrite from the popover for choosing expressions. The popover stays open (choosing can continue). Clicks while a reply for the same row is pending are discarded (a double click does not close the popover).
    private Task EditFromWatchAsync(Func<StatementOperationTarget, ObservationSetRow?, ObservationSetRow?> edit)
    {
        if (Surface is not WatchSurface surface)
        {
            return Task.CompletedTask;
        }

        var statement = StatementOf(surface.Target);
        return _pending.Contains((statement.ProjectStableKey, statement.RowStatementId))
            ? Task.CompletedTask
            : EditAsync(surface.Origin, statement, current => edit(statement, current), next: surface);
    }

    // Names of the Locals of the statement. Looks up the Map from the place of the statement (run and build). Empty for a statement without a place (a row of a project not in the focused run).
    private IReadOnlyList<string> LocalNamesOf(StatementOperationTarget statement) =>
        statement.Place is { } place && FocusRuns.Of(store, focus).FindRun(place.RunId)?.FindProject(place.BuildId) is { } project
            ? ValuesProjection.LocalNamesBeforeHit(project, statement.StatementId)
            : [];

    /// <summary>`Remove` was clicked in the confirm popover. Since it was confirmed, removes it along with its expressions (a set along with its rows).</summary>
    public Task ConfirmAsync() => Surface switch
    {
        ConfirmSurface { Kind: OperationKind.RemoveTracepoint } confirm => EditAsync(confirm.Origin, StatementOf(confirm.Target), RowEdits.RemoveTrace),
        ConfirmSurface { Kind: OperationKind.RemoveAllFromStatement } confirm => EditAsync(confirm.Origin, StatementOf(confirm.Target), _ => null),
        ConfirmSurface { Kind: OperationKind.DeleteSet, Target: ObservationSetOperationTarget set } confirm => RequestAsync(confirm.Origin, set, () => requests.RemoveSetAsync(set.SetId)),
        _ => Task.CompletedTask,
    };

    /// <summary>Substitute for the "clicked position" when operating by key: the bottom left (window coordinates) of the selected target in the list that has the key focus. If it cannot be obtained, near the top left of the window.</summary>
    public async Task<(double X, double Y)> KeyPointAsync()
    {
        try
        {
            var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/RealtimeDebugger.UI/Components/Shared/ShortcutKeys.razor.js");
            if (module is null)
            {
                return FallbackPoint;
            }

            await using (module)
            {
                return await module.InvokeAsync<double[]?>("selectedTargetPoint") is [var x, var y] ? (x, y) : FallbackPoint;
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            return FallbackPoint;
        }
    }

    private static readonly (double X, double Y) FallbackPoint = (80, 80);

    /// <summary>The statement the target belongs to (a statement is itself; a placed thing, the statement it is placed on).</summary>
    public static StatementOperationTarget StatementOf(OperationTarget target) => target switch
    {
        StatementOperationTarget statement => statement,
        PlacedOperationTarget placed => placed.Statement,
        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unknown operation target."),
    };

    /// <summary>Row in the current set for the target statement.</summary>
    public ObservationSetRow? RowOf(StatementOperationTarget target) =>
        GutterIntent.Of(store.ObservationConfiguration.Snapshot.Accepted, target.ProjectStableKey).RowsByStatement.GetValueOrDefault(target.RowStatementId);

    // A row without a wait is one whose wait was just requested (the fact has not come back yet), so the draft is the length that was placed.
    private static string WaitDraft(ObservationSetRow? row) =>
        (row?.Wait ?? RowEdits.InitialWait) is var wait && wait != Timeout.InfiniteTimeSpan ? ObservationSetsProjection.WaitText(wait) : string.Empty;

    private void Select(StatementOperationTarget target)
    {
        if (target.Place is { } place)
        {
            focus.JumpToStatement(place.RunId, place.BuildId, place.FileIndex, target.StatementId);
        }
    }

    // Rewrites a row of the current set. Closes the popover once requested (replaces it with the follow-up popover if there is one). If it did not get through, the notice bar of the requesting pane says so.
    // No repeated request until the request to the same row returns (double click).
    private async Task EditAsync(RequestOrigin origin, StatementOperationTarget target, Func<ObservationSetRow?, ObservationSetRow?> edit, OperationSurface? next = null)
    {
        var key = (target.ProjectStableKey, target.RowStatementId);
        if (!_pending.Add(key))
        {
            Show(null);
            return;
        }

        problems.Clear(origin);
        Surface = next;
        Changed?.Invoke();
        var setId = store.ObservationConfiguration.Snapshot.Accepted.CurrentSetId;
        try
        {
            await requests.UpdateObservationSetRowAsync(setId, target.ProjectStableKey, target.RowStatementId, edit);
            _pending.Remove(key);
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Operation request failed: StatementId={StatementId}", target.RowStatementId);
            _pending.Remove(key);
            // The follow-up popover (length of the wait) is not needed for a wait that could not be placed.
            if (next is not null && ReferenceEquals(Surface, next))
            {
                Surface = null;
            }

            problems.Report(origin, RequestProblem.RequestFailed);
            Changed?.Invoke();
        }
    }

    private async Task CopyAsync(string value)
    {
        try
        {
            await js.InvokeVoidAsync("navigator.clipboard.writeText", value);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // An environment where copying is impossible (permissions, after the circuit was disconnected). The state of the screen does not change, so only log it.
            logger.LogWarning(ex, "Clipboard write failed");
        }
    }

    private void Show(OperationSurface? surface)
    {
        if (ReferenceEquals(Surface, surface))
        {
            return;
        }

        Surface = surface;
        Changed?.Invoke();
    }
}
