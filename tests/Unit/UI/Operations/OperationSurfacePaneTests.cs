using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Problems;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using static RealtimeDebugger.Tests.Unit.UI.Operations.OperationSurfacePaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>
/// The host of the operation popovers and the execution (unit tests): how the menu is rendered (items, group boundaries, danger mark), and what a click on an item requests and the popover that follows.
/// The target is a "statement". Whichever pane opens it, it goes through the same place, so the pane tests cover only up to "opens the menu of this target".
/// </summary>
public sealed class OperationSurfacePaneTests
{
    /// <summary>The menu opens at the clicked point, the items are listed by name (the same in every pane), and a line separates the groups. A click outside closes it.</summary>
    [Fact]
    public void Menu_ShouldOpenAtThePoint_WithNamedItems_AndSeparatorsBetweenGroups()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();
        Assert.Empty(cut.FindAll("[data-operation-menu]"));

        cut.InvokeAsync(() => operations.OpenMenu(Target, RequestOrigin.ObservationSets, 120, 40));

        cut.WaitForAssertion(() => Assert.Contains("left: 120px", cut.Find("[data-operation-menu]").GetAttribute("style")), UnitTimeouts.Hang);
        Assert.Equal(
            ["Show in Code", "Filter Trace Log here", "Add tracepoint", "Watch…", "Add waitpoint", "Add note…", "Copy location"],
            cut.FindAll("[data-operation]").Select(item => item.TextContent.Trim()));
        // There is 1 section, so no heading; the 3 groups go │ add │ copy = 2 boundaries.
        Assert.Empty(cut.FindAll("[data-operation-section-heading]"));
        Assert.Equal(2, cut.FindAll(".operation-separator").Count);

        cut.Find(".popover-catcher").Click();
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// The menu of a statement with a value recording / wait is split into sections per target, each with a heading at its top (target mark + name. "file name:line" for the statement).
    /// The item names in a section do not have the target name (the heading tells what the operation is for). The note does not become a section but items of the statement section (`Edit note…`, `Remove note`). A line separates the sections, and the last one, `Remove all from this statement`, has no heading.
    /// </summary>
    [Fact]
    public void Menu_ShouldShowASectionPerTarget_WithAHeadingOfItsMarkAndName()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        Place(store, requests, Row(ProjectKey, 0, "x") with { Wait = Timeout.InfiniteTimeSpan, Note = "look here" });
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);

        Assert.Equal(
            ["statement", "tracepoint", "waitpoint", "statement"],
            cut.FindAll("[data-operation-section]").Select(section => section.GetAttribute("data-operation-section")));
        Assert.Equal(
            ["Program.cs:12", "Tracepoint", "Waitpoint"],
            cut.FindAll("[data-operation-section-heading]").Select(heading => heading.TextContent.Trim()));
        Assert.NotNull(cut.Find("[data-operation-section=tracepoint] [data-operation-section-heading] [data-mark=trace]"));
        Assert.NotNull(cut.Find("[data-operation-section=waitpoint] [data-operation-section-heading] [data-mark=waitInfinite]"));
        Assert.Equal(
            ["Watch…", "Skip locals", "Turn off", "Remove"],
            cut.FindAll("[data-operation-section=tracepoint] [data-operation]").Select(item => item.TextContent.Trim()));
        Assert.Equal(
            ["Length…", "Remove"],
            cut.FindAll("[data-operation-section=waitpoint] [data-operation]").Select(item => item.TextContent.Trim()));
        Assert.Equal(
            ["Show in Code", "Filter Trace Log here", "Edit note…", "Copy location", "Remove note"],
            cut.FindAll("[data-operation-section=statement]")[0].QuerySelectorAll("[data-operation]").Select(item => item.TextContent.Trim()));
        Assert.Equal("Remove all from this statement", cut.FindAll("[data-operation-section=statement]")[1].TextContent.Trim());
        // Lines only between sections (4 sections = 3 lines). None are drawn between the groups in a section.
        Assert.Equal(3, cut.FindAll(".operation-separator").Count);
    }

    /// <summary>The heading of a statement without a location is only the target name.</summary>
    [Fact]
    public void Menu_ShouldNameTheStatementSection_WhenTheStatementHasNoPlace()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        Place(store, requests, WaitRow(ProjectKey, 0, Timeout.InfiniteTimeSpan));
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenMenu(Target with { Place = null }, RequestOrigin.ObservationSets, 120, 40));

        cut.WaitForAssertion(() => Assert.Equal("Statement", cut.FindAll("[data-operation-section-heading]")[0].TextContent.Trim()), UnitTimeouts.Hang);
    }

    /// <summary>The confirm popover tells what is deleted (the value recording and the number of expressions, everything placed on the statement).</summary>
    [Fact]
    public void Confirm_ShouldSayWhatIsRemoved()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        Place(store, requests, Row(ProjectKey, 0, "x") with { Wait = Timeout.InfiniteTimeSpan });
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=removeTracepoint]").Click();
        Assert.Equal("Remove tracepoint and 1 watch expression?", cut.Find("[data-operation-confirm] .operation-message").TextContent.Trim());

        Open(cut, operations);
        cut.Find("[data-operation=removeAllFromStatement]").Click();
        Assert.Equal("Remove everything on this statement, including 1 watch expression?", cut.Find("[data-operation-confirm] .operation-message").TextContent.Trim());
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// The menu of an expression: `Edit…` (a nearby input if the opener cannot edit in place. Replaces it with the edited expression and keeps its position in the sequence), `Copy` (copies the expression), `Remove` (removes only that expression. The value recording remains).
    /// </summary>
    [Fact]
    public void Expression_ShouldBeEditedCopiedAndRemoved()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var row = Row(ProjectKey, 0, "order.Total", "order.Count");
        Place(store, requests, row);
        var expression = new ExpressionOperationTarget(Target, "order.Total");
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, expression);
        Assert.Equal(["Edit…", "Extent…", "Copy", "Remove"], cut.FindAll("[data-operation]").Select(item => item.TextContent.Trim()));
        cut.Find("[data-operation=editExpression]").Click();
        Assert.Equal("order.Total", cut.Find("[data-operation-input=editExpression] [data-operation-text]").GetAttribute("value"));
        cut.Find("[data-operation-text]").Input("order.Sum");
        cut.Find("[data-operation-text]").KeyDown("Enter");
        cut.WaitForAssertion(() => Assert.Equal(["order.Sum", "order.Count"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);

        OpenOn(cut, operations, expression);
        cut.Find("[data-operation=copyExpression]").Click();
        Assert.Equal("order.Total", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);

        Place(store, requests, row);
        OpenOn(cut, operations, expression);
        cut.Find("[data-operation=removeExpression]").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            var removed = requests.ObservationConfigurationCalls[1].Row!;
            Assert.Equal((true, "order.Count"), (removed.IsTracing, Assert.Single(removed.Expressions)));
        }, UnitTimeouts.Hang);
    }

    /// <summary>If the place that opened the menu can edit the text in place, `Edit…` passes it to the in-place input without a popover. If it says it cannot, the text is edited in a nearby input.</summary>
    [Fact]
    public void Edit_ShouldGoToTheOpenersInPlaceField_WhenItCanEditThere()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        Place(store, requests, Row(ProjectKey, 0, "order.Total") with { Note = "look here" });
        var edited = new List<OperationTarget>();
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenMenu(Target, RequestOrigin.ObservationSets, 120, 40, (target, _) => { edited.Add(target); return true; }));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation-menu]")), UnitTimeouts.Hang);
        cut.Find("[data-operation=editNote]").Click();
        Assert.Equal([new NoteOperationTarget(Target)], edited);
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
        Assert.Empty(cut.FindAll("[data-operation-input]"));

        cut.InvokeAsync(() => operations.OpenMenu(new ExpressionOperationTarget(Target, "order.Total"), RequestOrigin.Values, 120, 40, (_, _) => false));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation-menu]")), UnitTimeouts.Hang);
        cut.Find("[data-operation=editExpression]").Click();
        Assert.NotNull(cut.Find("[data-operation-input=editExpression]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>`Add tracepoint`: places a value recording that is on, and closes the menu. `Turn off` in the value recording section turns it off and leaves the expressions.</summary>
    [Fact]
    public void AddTracepoint_ThenTurnOff_ShouldRequestTheRowEdit_AndCloseTheMenu()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=addTracepoint]").Click();
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ProjectKey, (int?)0, true), (call.ProjectStableKey, call.StatementId, call.Row!.IsTracing));
            Assert.Empty(cut.FindAll("[data-operation-menu]"));
        }, UnitTimeouts.Hang);

        var row = Row(ProjectKey, 0, "x");
        Place(store, requests, row);
        Open(cut, operations);
        cut.Find("[data-operation=turnTracepointOff]").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            Assert.Equal(row with { Trace = row.Trace! with { Enabled = false } }, requests.ObservationConfigurationCalls[1].Row);
        }, UnitTimeouts.Hang);
    }

    /// <summary>
    /// `Watch…`: shows the popover for choosing expressions near the clicked point. For a statement whose Locals cannot be looked up, only the input for typing an expression.
    /// Typing and Enter add the expression (the value recording is also turned on), and the input is cleared and the popover stays open (typing can continue). Enter on an empty input requests nothing.
    /// </summary>
    [Fact]
    public void Watch_ShouldOpenWithOnlyTheField_WithoutLocals_AndEnterAddsTheExpressionAndStaysOpen()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=watch]").Click();
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
        Assert.Contains("left: 120px", cut.Find("[data-watch-popover]").GetAttribute("style"));
        Assert.Empty(cut.FindAll("[data-watch-local]"));
        Assert.Empty(cut.FindAll("[data-watch-expression]"));
        cut.Find("[data-watch-input]").KeyDown("Enter");
        Assert.NotEmpty(cut.FindAll("[data-watch-popover]"));
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find("[data-watch-input]").Input(" order.Total ");
        cut.Find("[data-watch-input]").KeyDown("Enter");

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((true, "order.Total"), (call.Row!.IsTracing, Assert.Single(call.Row.Expressions)));
            Assert.Equal(string.Empty, cut.Find("[data-watch-input]").GetAttribute("value"));
            Assert.NotEmpty(cut.FindAll("[data-watch-popover]"));
        }, UnitTimeouts.Hang);
    }

    /// <summary>`Add note…` can create a row with only a note. `Edit note…` in the statement section shows the input filled with the current note, and clearing it and pressing Enter deletes the note.</summary>
    [Fact]
    public void Note_ShouldBeAddedOnABareStatement_AndEditedFromTheCurrentText()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=addNote]").Click();
        cut.Find("[data-operation-text]").Input("look here");
        cut.Find("[data-operation-text]").KeyDown("Enter");
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal(("look here", (TraceIntent?)null, (TimeSpan?)null), (call.Row!.Note, call.Row.Trace, call.Row.Wait));
        }, UnitTimeouts.Hang);

        var row = Row(ProjectKey, 0) with { Note = "look here" };
        Place(store, requests, row);
        Open(cut, operations);
        Assert.Empty(cut.FindAll("[data-operation=addNote]"));
        cut.Find("[data-operation=editNote]").Click();
        Assert.Equal("look here", cut.Find("[data-operation-text]").GetAttribute("value"));
        cut.Find("[data-operation-text]").Input(string.Empty);
        cut.Find("[data-operation-text]").KeyDown("Enter");
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            Assert.Equal(row with { Note = null }, requests.ObservationConfigurationCalls[1].Row);
        }, UnitTimeouts.Hang);
    }

    /// <summary>`Add waitpoint`: places a wait with the initial length (500 ms), and then shows the length popover (`∞`, milliseconds) with that length in the input. Typing and Enter set that length and close it.</summary>
    [Fact]
    public void AddWaitpoint_ShouldPlaceTheInitialWait_ThenOfferTheLength()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=addWaitpoint]").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(TimeSpan.FromMilliseconds(500), Assert.Single(requests.ObservationConfigurationCalls).Row!.Wait);
            Assert.Contains("left: 120px", cut.Find("[data-operation-wait]").GetAttribute("style"));
        }, UnitTimeouts.Hang);
        Assert.NotNull(cut.Find("[data-wait-choice=infinite]"));
        Assert.Equal("500", cut.Find("[data-wait-ms]").GetAttribute("value"));

        cut.Find("[data-wait-ms]").Input("250");
        cut.Find("[data-wait-ms]").KeyDown("Enter");
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            Assert.Equal(TimeSpan.FromMilliseconds(250), requests.ObservationConfigurationCalls[1].Row!.Wait);
            Assert.Empty(cut.FindAll("[data-operation-wait]"));
        }, UnitTimeouts.Hang);
    }

    /// <summary>
    /// Removing a value recording with expressions, and remove all, confirm in a nearby popover before requesting (the expressions someone wrote disappear with it). Esc makes no request.
    /// Items that also delete expressions have the danger mark in the menu too. Without expressions, the request is made without confirmation.
    /// </summary>
    [Fact]
    public void Remove_ShouldConfirmInAPopover_OnlyWhenExpressionsGoWithIt()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var row = Row(ProjectKey, 0, "x", "y") with { Wait = Timeout.InfiniteTimeSpan };
        Place(store, requests, row);
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        Assert.Equal("true", cut.Find("[data-operation=removeTracepoint]").GetAttribute("data-danger"));
        Assert.Null(cut.Find("[data-operation=removeWaitpoint]").GetAttribute("data-danger"));
        cut.Find("[data-operation=removeTracepoint]").Click();
        Assert.Contains("2", cut.Find("[data-operation-confirm=removeTracepoint]").TextContent);
        cut.Find("[data-operation-confirm]").KeyDown("Escape");
        Assert.Empty(cut.FindAll("[data-operation-confirm]"));
        Assert.Empty(requests.ObservationConfigurationCalls);

        Open(cut, operations);
        cut.Find("[data-operation=removeTracepoint]").Click();
        cut.Find("[data-operation-confirm-choice=remove]").Click();
        cut.WaitForAssertion(() => Assert.Equal(row with { Trace = null }, Assert.Single(requests.ObservationConfigurationCalls).Row), UnitTimeouts.Hang);

        Open(cut, operations);
        cut.Find("[data-operation=removeWaitpoint]").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            Assert.Empty(cut.FindAll("[data-operation-confirm]"));
        }, UnitTimeouts.Hang);

        Open(cut, operations);
        cut.Find("[data-operation=removeAllFromStatement]").Click();
        cut.Find("[data-operation-confirm-choice=remove]").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(3, requests.ObservationConfigurationCalls.Count);
            Assert.Null(requests.ObservationConfigurationCalls[2].Row);
        }, UnitTimeouts.Hang);
    }

    /// <summary>`Show in Code` makes the statement the Focus. `Filter Trace Log here` moves the Focus, and then asks Trace Log to narrow down to the statement.</summary>
    [Fact]
    public void Go_ShouldMoveTheFocus_AndAskTheTraceLogToNarrow()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var focus = context.Services.GetRequiredService<FocusState>();
        var narrowed = new List<TraceLogPlaceDepth>();
        operations.TraceLogNarrowRequested += narrowed.Add;
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=showInCode]").Click();
        Assert.Equal((RunId, BuildId, 3, 0), (focus.RunId, focus.BuildId, focus.FileIndex, focus.StatementId));
        Assert.Empty(narrowed);

        Open(cut, operations);
        cut.Find("[data-operation=filterTraceLogHere]").Click();
        Assert.Equal([TraceLogPlaceDepth.Statement], narrowed);
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    [Fact]
    public void CopyLocation_ShouldWriteFileAndLineToTheClipboard()
    {
        using var context = CreateContext(out _, out var operations, out _);
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=copyLocation]").Click();

        var written = Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]);
        Assert.Equal("src/App/Program.cs:12", written.Arguments[0]);
    }

    /// <summary>
    /// If the request did not get through (an exception), no popover is shown, and it becomes a problem of the pane that opened the menu (the notice bar of that pane tells it). While waiting for the reply, the row is pending (never requested twice).
    /// The next request from that pane discards the previous problem.
    /// </summary>
    [Fact]
    public void Request_ShouldMarkTheRowPending_AndGiveTheFailureToTheOpeningPane_WhenItThrows()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        var pending = new TaskCompletionSource<ObservationConfigurationAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.ObservationConfigurationHandler = _ => pending.Task;
        var cut = context.Render<OperationSurfacePane>();

        Open(cut, operations);
        cut.Find("[data-operation=addTracepoint]").Click();
        cut.WaitForAssertion(() => Assert.True(operations.IsPending(ProjectKey, 0)), UnitTimeouts.Hang);
        cut.InvokeAsync(() => operations.RunAsync(Target, OperationKind.AddTracepoint, RequestOrigin.ObservationSets, 120, 40));
        Assert.Single(requests.ObservationConfigurationCalls);

        pending.SetException(new InvalidOperationException("boom"));
        cut.WaitForAssertion(() =>
        {
            Assert.False(operations.IsPending(ProjectKey, 0));
            Assert.Equal(RequestProblem.RequestFailed, problems.Of(RequestOrigin.ObservationSets));
        }, UnitTimeouts.Hang);
        Assert.Null(problems.Of(RequestOrigin.Code));
        Assert.Empty(cut.FindAll(".popover-card"));

        requests.ObservationConfigurationHandler = _ => Task.FromResult(ObservationConfigurationAcceptance.Accepted(2, []));
        Open(cut, operations);
        cut.Find("[data-operation=addTracepoint]").Click();
        cut.WaitForAssertion(() => Assert.Null(problems.Of(RequestOrigin.ObservationSets)), UnitTimeouts.Hang);
    }

    private static void Open(IRenderedComponent<OperationSurfacePane> cut, ObjectOperations operations) => OpenOn(cut, operations, Target);
}
