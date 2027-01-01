using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.ObservationConfiguration;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration.ObservationSetsPaneHarness;
using static RealtimeDebugger.Tests.Unit.UI.Support.UiProjectStateBuilder;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>
/// The route of the observation sets pane: the heading is always the one current set (default always exists), and changing to another set is done from the `▾` list.
/// The notes of the set and rows are edited in place. When the route has keyboard focus, ↑ ↓ move the Focus to the previous / next row.
/// </summary>
public sealed class ObservationSetsPaneCurrentSetTests
{
    /// <summary>Even when the intent is empty, the heading of default always exists (the pane does not go into the empty state), and it is the current set. There are no rows, and only the place for rows shows guidance on how to place one. The heading has no ◉.</summary>
    [Fact]
    public void EmptyIntent_ShouldRenderTheDefaultSetHeading_AsTheCurrentSet()
    {
        using var context = CreateContext(out _, out _, out _);
        var cut = context.Render<ObservationSetsPane>();

        var pane = cut.Find("[data-pane-content=ObservationSets]");
        Assert.Equal(("0", ObservationSet.DefaultId), (pane.GetAttribute("data-row-count"), pane.GetAttribute("data-current-set")));
        Assert.Equal(2, cut.FindAll(".empty-state").Count);
        Assert.Single(cut.FindAll("[data-set-empty] .empty-state"));
        // The always-on group has no screenshot either: it tells how to add one (no project is in focus, so it says what to select first).
        var screenshotsEmpty = Assert.Single(cut.FindAll("[data-screenshots-empty] .empty-state"));
        Assert.Contains("select a file of its project", screenshotsEmpty.TextContent, StringComparison.Ordinal);
        var heading = Assert.Single(cut.FindAll(SetItem));
        Assert.Equal(ObservationSet.DefaultId, heading.GetAttribute("data-set-id"));
        Assert.DoesNotContain("◉", heading.TextContent);
        Assert.Empty(cut.FindAll("[data-focus-set]"));
    }

    /// <summary>
    /// `▾` shows the list of all sets (a dialog, in id order). 1 row = name and number of rows; the row of the current set has data-current and the number of problems.
    /// A click on a row that is not the current set requests, without confirmation, to make that set the current set and closes the list (the hover tells that the waits of the current set are released).
    /// The display changes only after the fact (configuration) comes back. A click on the row of the current set closes it without a request.
    /// </summary>
    [Fact]
    public void ChooseSet_ShouldListAllSets_AndMakeThePressedOneCurrent()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().WithBinding(ObservationConfigurationKind.Tracepoint, Unbound(42)).Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets(
            [Default(Row(ProjectKey, 0)), Set("probe", Row(ProjectKey, 42)) with { Name = "Probe" }, Set("paused", Row(ProjectKey, 1), Row(ProjectKey, 2))],
            "probe"));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        Assert.Empty(cut.FindAll("[data-set-chooser]"));
        // The heading also folds the rows not in effect into a count badge (the same form as the rows of the list).
        Assert.Equal("1", cut.Find($"{SetItem} [data-badge=unbound]").TextContent.Trim());

        cut.Find($"{SetItem} [data-config-action=chooseSet]").Click();

        var choices = cut.FindAll("[data-set-choice]");
        Assert.Equal(
            [(ObservationSet.DefaultId, "false", null), ("paused", "false", null), ("probe", "true", "1")],
            choices.Select(choice => (choice.GetAttribute("data-set-choice"), choice.GetAttribute("data-current"), choice.GetAttribute("data-problems"))));
        Assert.Contains("Probe", choices[2].TextContent);
        Assert.Contains("2 rows", choices[1].TextContent);
        Assert.Contains("released", choices[1].GetAttribute("title"));

        cut.Find("[data-set-choice='probe']").Click();
        Assert.Empty(cut.FindAll("[data-set-chooser]"));
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find($"{SetItem} [data-config-action=chooseSet]").Click();
        cut.Find("[data-set-choice='paused']").Click();

        Assert.Empty(cut.FindAll("[data-set-chooser]"));
        Assert.Empty(cut.FindAll("[data-confirm]"));
        cut.WaitForAssertion(() => Assert.Equal((ObservationConfigurationOperation.SetCurrentSet, "paused"), (Assert.Single(requests.ObservationConfigurationCalls).Operation, requests.ObservationConfigurationCalls[0].SetId)), UnitTimeouts.Hang);
        // It stays the current set until the fact comes back (the display does not get ahead). Once it comes back, the heading and rows change.
        Assert.Equal("probe", cut.Find(SetItem).GetAttribute("data-set-id"));
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets(
            [Default(Row(ProjectKey, 0)), Set("probe", Row(ProjectKey, 42)) with { Name = "Probe" }, Set("paused", Row(ProjectKey, 1), Row(ProjectKey, 2))],
            "paused"));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("paused", cut.Find(SetItem).GetAttribute("data-set-id"));
            Assert.Equal(["1", "2"], cut.FindAll(RowItem).Select(row => row.GetAttribute("data-stmt-id")));
        }, UnitTimeouts.Hang);
    }

    /// <summary>
    /// The note of the set is next to the name in the heading. Faint guidance text if there is none. There is no pencil for editing; a double-click, or `Edit note…` in the menu of the set (`⋯` of the heading, right-click on the note),
    /// shows the in-place input, and Enter makes the request (the id stays). No request if unchanged. Committing it empty deletes the note (requests null).
    /// </summary>
    [Fact]
    public void SetNote_ShouldBeEditedInPlace_AndEmptyRemovesIt()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0)) with { Note = "Order flow" });
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        Assert.Equal(("true", "Order flow"), (cut.Find("[data-set-note]").GetAttribute("data-set-note"), cut.Find(".configuration-set-note-text").TextContent));
        Assert.Empty(cut.FindAll("[data-config-action=editSetNote]"));
        Assert.Equal("set", cut.Find("[data-set-note]").GetAttribute("data-op-target"));

        cut.Find(".configuration-set-note-text").DoubleClick();
        cut.Find("[data-set-note-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find($"{SetItem} [data-config-action=more]").Click();
        surface.Find("[data-operation=editSetNote]").Click();
        Assert.Empty(surface.FindAll("[data-operation-input]"));
        cut.Find("[data-set-note-input]").Input("Checkout: pay, then ship");
        cut.Find("[data-set-note-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.SetSetNote, ObservationSet.DefaultId, "Checkout: pay, then ship"), (call.Operation, call.SetId, call.Note));
        }, UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-set-note-input]"));

        cut.Find("[data-set-note]").ContextMenu(new MouseEventArgs { ClientX = 40, ClientY = 60 });
        surface.Find("[data-operation=editSetNote]").Click();
        cut.Find("[data-set-note-input]").Input("  ");
        cut.Find("[data-set-note-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal((ObservationConfigurationOperation.SetSetNote, (string?)null), (requests.ObservationConfigurationCalls[^1].Operation, requests.ObservationConfigurationCalls[^1].Note)), UnitTimeouts.Hang);
    }

    /// <summary>
    /// The tiers of a row always have the same roles: tier 1 is the statement (its place, note and text), tier 2 the expressions (blank if none). The note has no edit pencil.
    /// A double-click edits the note in place, Enter requests the row note (expressions and wait do not change), Esc closes without a request, and committing it empty deletes it.
    /// Right-click on it opens its menu, and `Edit…` uses the in-place input without a popover (because the text is in the row).
    /// </summary>
    [Fact]
    public void RowNote_ShouldBeEditedInPlace_FromADoubleClickOrItsMenu_KeepingTheRestOfTheRow()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        var noted = Row(ProjectKey, 0, "x") with { Note = "the order arrives" };
        store.ObservationConfiguration = StateOf(Default(noted, Row(ProjectKey, 1)));
        requests.Rows[(ObservationSet.DefaultId, ProjectKey, 0)] = noted;
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        const string First = $"{RowItem}[data-stmt-id='0']";

        Assert.Equal("true", cut.Find(First).GetAttribute("data-note"));
        Assert.Equal("the order arrives", cut.Find($"{First} .observation-statement-line [data-row-note]").TextContent);
        Assert.Equal("note", cut.Find($"{First} .observation-note").GetAttribute("data-op-target"));
        Assert.Contains("Program.cs:1", cut.Find($"{First} .observation-statement-line").TextContent);
        Assert.NotNull(cut.Find($"{First} .observation-statement-line [data-statement-text]"));
        // For a row with neither a note nor expressions too, tier 1 has the same statement form, and tier 2 is blank.
        const string Second = $"{RowItem}[data-stmt-id='1']";
        Assert.Null(cut.Find(Second).GetAttribute("data-note"));
        Assert.Contains("Program.cs:2", cut.Find($"{Second} .observation-statement-line").TextContent);
        Assert.Equal(string.Empty, cut.Find($"{Second} .observation-detail-line").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-config-action=editNote]"));

        cut.Find($"{First} .observation-note").DoubleClick();
        cut.Find("[data-note-input]").Input("typo");
        cut.Find("[data-note-input]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-note-input]")), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find($"{First} .observation-note").DoubleClick();
        Assert.Equal("the order arrives", cut.Find("[data-note-input]").GetAttribute("value"));
        cut.Find("[data-note-input]").Input("payment is checked");
        cut.Find("[data-note-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(noted with { Note = "payment is checked" }, Assert.Single(requests.ObservationConfigurationCalls).Row), UnitTimeouts.Hang);

        cut.Find($"{First} .observation-note").ContextMenu();
        Assert.Equal(["editNote", "removeNote"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=editNote]").Click();
        Assert.Empty(surface.FindAll("[data-operation-input]"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"{First} [data-note-input]")), UnitTimeouts.Hang);
        cut.Find("[data-note-input]").Input(string.Empty);
        cut.Find("[data-note-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(noted with { Note = null }, requests.ObservationConfigurationCalls[^1].Row), UnitTimeouts.Hang);
    }

    /// <summary>
    /// Expressions appear in tier 2 of the row as the expression mark + the sequence of expressions (in configuration order). A double-click on an expression edits it in place (keeping its position in the sequence),
    /// and right-click opens the menu of the expression (`Edit…` is the in-place input, `Remove` removes only that expression).
    /// </summary>
    [Fact]
    public void RowExpressions_ShouldShowOnTheSecondLine_AndBeEditedInPlace_OrFromTheirMenu()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var row = Row(ProjectKey, 0, "order.Total", "order.Count") with { Note = "look here" };
        store.ObservationConfiguration = StateOf(Default(row));
        requests.Rows[(ObservationSet.DefaultId, ProjectKey, 0)] = row;
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();

        Assert.Equal("2", cut.Find(RowItem).GetAttribute("data-expression-count"));
        Assert.NotNull(cut.Find($"{RowItem} .observation-detail-line .observation-expressions [data-mark=expression]"));
        Assert.Equal(
            [("order.Total", "expression"), ("order.Count", "expression")],
            cut.FindAll($"{RowItem} [data-row-expression]").Select(item => (item.GetAttribute("data-row-expression"), item.GetAttribute("data-op-target"))));
        Assert.NotNull(cut.Find($"{RowItem} .observation-statement-line [data-row-note]"));

        cut.Find($"{RowItem} [data-row-expression='order.Total']").DoubleClick();
        Assert.Equal("order.Total", cut.Find("[data-expression-input='order.Total']").GetAttribute("value"));
        cut.Find("[data-expression-input]").Input("order.Sum");
        cut.Find("[data-expression-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Equal(["order.Sum", "order.Count"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);

        cut.Find($"{RowItem} [data-row-expression='order.Count']").ContextMenu();
        Assert.Equal(["editExpression", "expressionExtent", "copyExpression", "removeExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=removeExpression]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["order.Sum"], requests.ObservationConfigurationCalls[^1].Row!.Expressions), UnitTimeouts.Hang);

        cut.Find($"{RowItem} [data-row-expression='order.Total']").ContextMenu();
        surface.Find("[data-operation=editExpression]").Click();
        Assert.Empty(surface.FindAll("[data-operation-input]"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-expression-input='order.Total']")), UnitTimeouts.Hang);
        cut.Find("[data-expression-input]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-expression-input]")), UnitTimeouts.Hang);
        Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
    }

    /// <summary>↑ ↓ on the route move the Focus to the previous / next row that is in the Map (Unbound rows are skipped). If there is no selected row, ↓ goes to the first one. It stops at the ends.</summary>
    [Fact]
    public void ArrowKeys_ShouldMoveTheFocusAlongTheRoute_SkippingRowsNotInTheMap()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 1), Row(ProjectKey, 42), Row(ProjectKey, 0)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var route = cut.Find("[data-route]");

        route.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal(1, focus.StatementId);
        route.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal(0, focus.StatementId);
        route.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal(0, focus.StatementId);
        route.KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal(1, focus.StatementId);
    }

    /// <summary>The shape of the wait slot of a row is chosen by the length of the wait: infinite = a round pause, finite = a round clock. The text next to it (`∞`, `700 ms`) stays as is.</summary>
    [Fact]
    public void WaitFrame_ShouldChooseTheShape_ByTheLengthOfTheWait()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(WaitRow(ProjectKey, 0, Timeout.InfiniteTimeSpan), WaitRow(ProjectKey, 1, TimeSpan.FromMilliseconds(700))));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        Assert.Equal(
            ["waitInfinite", "waitFinite"],
            cut.FindAll($"{RowItem} [data-row-frame=wait] [data-mark]").Select(mark => mark.GetAttribute("data-mark")));
    }

    /// <summary>At the end of a row, the mark that threads are held there (the same as the heading of Values: the wait shape + the number of threads, and the hover). A rejected expression overlays `!` on the value recording slot (the judgment of the row is warning), and the hover of the slot tells the expression and the reason.</summary>
    [Fact]
    public void Rows_ShouldShowHeldThreads_AndRejectedExpressionsOnTheTraceFrame()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run()
            .WithHeld(statementId: 0, 7, 9)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Bound(1))
            .WithCompilationFeedback(new TraceValueExpressionCompilationResult(
                1, "order.Total", TraceValueExpressionCompilationStatus.UnknownVariable, "order is not captured"))
            .Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0), Row(ProjectKey, 1, "order.Total")));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        var held = cut.Find($"{RowItem}[data-stmt-id='0']");
        var mark = held.QuerySelector("[data-held-mark]")!;
        Assert.Equal(("2", null, "infinite", "2"), (held.GetAttribute("data-held-infinite"), held.GetAttribute("data-held-finite"), mark.GetAttribute("data-held-mark"), mark.TextContent.Trim()));
        Assert.StartsWith("held: 2 thread(s), no time limit", mark.ParentElement!.GetAttribute("title"));
        Assert.Equal(("ok", null), (held.GetAttribute("data-judgement"), held.QuerySelector("[data-mark-overlay]")));

        // Even if the value recording is in effect (bound), an expression rejected at compile is a problem of the value recording: `!` is overlaid on the slot, and the expression and reason are in the hover of the slot.
        var rejected = cut.Find($"{RowItem}[data-stmt-id='1']");
        var frame = rejected.QuerySelector("[data-row-frame=trace]")!;
        Assert.Equal(("warning", "bound", "problem"), (rejected.GetAttribute("data-judgement"), rejected.GetAttribute("data-trace-binding"), frame.QuerySelector("[data-mark-overlay]")!.GetAttribute("data-mark-overlay")));
        Assert.Contains("order.Total", frame.GetAttribute("title"));
        Assert.Contains("order is not captured", frame.GetAttribute("title"));
        Assert.EndsWith("\nClick to remove the tracepoint (its watch expressions go with it)", frame.GetAttribute("title"));
        Assert.Equal("true", cut.Find($"{RowItem}[data-stmt-id='1'] [data-row-expression='order.Total']").GetAttribute("data-rejected"));
        Assert.Null(cut.Find($"{RowItem}[data-stmt-id='1']").GetAttribute("data-held-infinite"));
    }
}
