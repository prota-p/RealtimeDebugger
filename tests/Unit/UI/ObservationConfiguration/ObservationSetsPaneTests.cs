using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.ObservationConfiguration;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration.ObservationSetsPaneHarness;
using static RealtimeDebugger.Tests.Unit.UI.Support.UiProjectStateBuilder;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>
/// The observation sets pane (unit tests): data-* of the heading, rows, and always-on items; row click → Focus; operations on sets, rows, and `Screenshot` → input to the Request Adapter; pending; notice bars (persistence failure / Notice / not getting through).
/// <c>ObservationSetsProjectionTests</c> covers the rules of the projection. The store and the Request Adapter are stand-ins, and the loop (acceptance → event → fact) is not run.
/// </summary>
public sealed class ObservationSetsPaneTests
{
    /// <summary>
    /// The items are the heading of the current set → rows (expressions are folded into the rows). The judgment of the focused run is in data-binding, and only rows with a location are jumpable. The current set appears in data-current-set of the pane and data-set-id of the heading.
    /// What is sent and has its project but has no report is pending (the judgment has not arrived yet). data-trace of a row without a value recording is none.
    /// </summary>
    [Fact]
    public void Items_ShouldExposeIntentAndJudgement_AsDataAttributes()
    {
        using var context = CreateContext(out _, out _, out var store);
        var run = Run().WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Unbound(42)).Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0, "x"), Row(ProjectKey, 42), WaitRow(ProjectKey, 1, Timeout.InfiniteTimeSpan)));
        var cut = context.Render<ObservationSetsPane>();

        // The heat bar and the `Always` heading say what they are in the hover.
        Assert.All(cut.FindAll($"{RowItem} .heat-bar"), bar => Assert.NotEmpty(bar.GetAttribute("title")!));
        Assert.NotEmpty(cut.Find("[data-config-group=always] .configuration-group-label").GetAttribute("title")!);

        // Focusing the run attaches the judgments. The count is of rows only; the heading fixed at the top is not counted. Expressions are folded into the rows (not made items).
        var pane = cut.Find("[data-pane-content=ObservationSets]");
        Assert.Equal(("3", ObservationSet.DefaultId), (pane.GetAttribute("data-row-count"), pane.GetAttribute("data-current-set")));
        Focus(context).SelectFile(run.RunId, run.Projects.Single().BuildId, 0);

        cut.WaitForAssertion(() =>
        {
            var items = cut.FindAll("[data-config-row]");
            Assert.Equal(["set", "row", "row", "row"], items.Select(item => item.GetAttribute("data-config-kind")));
            Assert.Equal([null, "bound", "unbound", "pending"], items.Select(item => item.GetAttribute("data-binding")));
            Assert.Equal([null, "true", "false", "true"], items.Select(item => item.GetAttribute("data-jumpable")));
            Assert.Equal([ObservationSet.DefaultId, null, null, null], items.Select(item => item.GetAttribute("data-set-id")));
            Assert.Equal([null, "0", "42", "1"], items.Select(item => item.GetAttribute("data-stmt-id")));
            Assert.Equal([null, "on", "on", "none"], items.Select(item => item.GetAttribute("data-trace")));
            Assert.Equal([null, "bound", "unbound", null], items.Select(item => item.GetAttribute("data-trace-binding")));
            Assert.Equal([null, "ok", "warning", "pending"], items.Select(item => item.GetAttribute("data-judgement")));
            Assert.Equal("waiting", items[3].QuerySelector("[data-row-frame=wait] [data-mark-overlay]")!.GetAttribute("data-mark-overlay"));
        }, UnitTimeouts.Hang);
    }

    /// <summary>A set without rows is not left blank but shows guidance on how to place one (not shown if there are rows).</summary>
    [Fact]
    public void EmptySet_ShouldShowHowToPlaceRows()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.ObservationConfiguration = StateOf(Default());
        var cut = context.Render<ObservationSetsPane>();

        Assert.NotEmpty(cut.Find("[data-set-empty]").TextContent.Trim());

        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0)));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-set-empty]")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// A row shows the file name and line first, and the folder and method on hover. The judgment is not text but a `!` overlay on the slot mark (data-judgement of the row is bound = ok, unbound = warning. The text is in the hover of the slot).
    /// The value recording and wait slots are the same part as the gutter, and only a slot with a mark is a target (data-op-target). The wait slot has the length added as text. A slot without a value recording has the off shape (hollow).
    /// </summary>
    [Fact]
    public void Rows_ShouldLeadWithFileNameAndLine_MarkTheJudgement_AndShowTheWaitAsAMark()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey(ProjectKey)
            .WithFile("Util/Calculator.cs")
            .WithStatement(0, startLine: 7, endLine: 7)
            .WithStatement(0, startLine: 8, endLine: 8)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Unbound(42))
            .Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0), Row(ProjectKey, 42), WaitRow(ProjectKey, 1, TimeSpan.FromMilliseconds(700))));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        var first = cut.Find($"{RowItem}[data-stmt-id='0']");
        Assert.Equal("Calculator.cs:7", first.QuerySelector(".observation-file")!.TextContent);
        Assert.StartsWith("Util/Calculator.cs:7", first.QuerySelector(".observation-main")!.GetAttribute("title"));
        Assert.Equal(("ok", null), (first.GetAttribute("data-judgement"), first.QuerySelector("[data-mark-overlay]")));
        var unbound = cut.Find($"{RowItem}[data-stmt-id='42']");
        Assert.Equal(("warning", "problem", "problem"), (unbound.GetAttribute("data-judgement"), unbound.QuerySelector("[data-row-frame=trace] [data-mark-overlay]")!.GetAttribute("data-mark-overlay"), unbound.QuerySelector("[data-row-frame=trace] [data-mark=trace]")!.GetAttribute("data-mark-state")));
        Assert.StartsWith("not matched to the running build", unbound.QuerySelector("[data-row-frame=trace]")!.GetAttribute("title"));

        var waiting = cut.Find($"{RowItem}[data-stmt-id='1']");
        var w = waiting.QuerySelector("[data-row-frame=wait]")!;
        Assert.Equal(("true", "waitpoint", "on"), (w.GetAttribute("data-frame-placed"), w.GetAttribute("data-op-target"), w.QuerySelector("[data-mark=waitFinite]")!.GetAttribute("data-mark-state")));
        Assert.Equal("700 ms", waiting.QuerySelector("[data-wait-length]")!.TextContent.Trim());
        Assert.Equal("700", waiting.GetAttribute("data-wait"));
        var trace = waiting.QuerySelector("[data-row-frame=trace]")!;
        Assert.Equal(("off", "false", null), (trace.QuerySelector("[data-mark=trace]")!.GetAttribute("data-mark-state"), trace.GetAttribute("data-frame-placed"), trace.GetAttribute("data-op-target")));
        Assert.Equal("on", first.QuerySelector("[data-row-frame=trace] [data-mark=trace]")!.GetAttribute("data-mark-state"));
        Assert.Equal("tracepoint", first.QuerySelector("[data-row-frame=trace]")!.GetAttribute("data-op-target"));
        Assert.Null(waiting.GetAttribute("data-selected"));
        Assert.Equal("false", first.QuerySelector("[data-row-frame=wait]")!.GetAttribute("data-frame-placed"));
        Assert.Null(first.QuerySelector("[data-wait-length]"));
        Assert.Empty(cut.FindAll("[data-config-action=toggleTrace]"));
    }

    /// <summary>A row shows the text of the statement it was placed on after the location, and leaves the method to the hover. A row of a project not in the focused run is made readable by the file name and statement text held in the configuration, and its slot marks are dimmed (notInRun).</summary>
    [Fact]
    public void Rows_ShouldShowTheStatementText_AndReadWithoutTheRun()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(
            Row(ProjectKey, 0) with { Anchor = new StatementAnchor("Program.cs", "Program.Main()", "var x = 1;", 0) },
            Row("src/Other", 3) with { Anchor = new StatementAnchor("Lib/Worker.cs", "Worker.Run()", "Thread.Sleep(100);", 0) }));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        var located = cut.Find($"{RowItem}[data-stmt-id='0']");
        Assert.Equal(("Program.cs:1", "var x = 1;"), (located.QuerySelector(".observation-file")!.TextContent, located.QuerySelector("[data-statement-text]")!.TextContent));

        var elsewhere = cut.Find($"{RowItem}[data-stmt-id='3']");
        Assert.Equal(("Worker.cs", "Thread.Sleep(100);"), (elsewhere.QuerySelector(".observation-file")!.TextContent, elsewhere.QuerySelector("[data-statement-text]")!.TextContent));
        Assert.StartsWith("Lib/Worker.cs Worker.Run()\nThread.Sleep(100);", elsewhere.QuerySelector(".observation-main")!.GetAttribute("title"));
        Assert.Equal(("notInRun", "notInRun"), (elsewhere.GetAttribute("data-binding"), elsewhere.GetAttribute("data-judgement")));
        Assert.Equal(("true", null), (elsewhere.QuerySelector("[data-row-frame=trace] [data-mark-dim]")!.GetAttribute("data-mark-dim"), elsewhere.QuerySelector("[data-mark-overlay]")));
    }

    /// <summary>
    /// Only the heading and rows of the one current set are shown (rows of other sets are not shown). Only rows whose value recording is off and that have no wait are dimmed (not sent = notSent).
    /// Even if the value recording is off, a row with a wait is sent, so it is not dimmed. The heading has no On switch.
    /// </summary>
    [Fact]
    public void Rows_ShouldDimOnlyRowsWithTheTraceOffAndNoWait()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.ObservationConfiguration = StateOf(
            Default(
                Row(ProjectKey, 0, "x") with { Trace = TraceIntent.Of("x") with { Enabled = false } },
                Row(ProjectKey, 1) with { Trace = new TraceIntent(Enabled: false, []), Wait = Timeout.InfiniteTimeSpan },
                Row(ProjectKey, 2)),
            Set("probe", Row(ProjectKey, 3)));
        var cut = context.Render<ObservationSetsPane>();

        Assert.Equal(
            [("0", "off", "notSent"), ("1", "off", "notInRun"), ("2", "on", "notInRun")],
            cut.FindAll(RowItem).Select(item => (item.GetAttribute("data-stmt-id"), item.GetAttribute("data-trace"), item.GetAttribute("data-binding"))));
        Assert.Empty(cut.FindAll("[data-config-action=toggleEnabled]"));
        Assert.Empty(cut.FindAll("[data-set-enabled]"));
    }

    /// <summary>A click on a row jumps to its statement (an operation that changes the Focus). A row not in the Map (Unbound) does not move the Focus when clicked.</summary>
    [Fact]
    public void RowClick_ShouldJumpToStatement_WhenLocated()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 1), Row(ProjectKey, 42)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        cut.Find("[data-config-row][data-stmt-id='42']").Click();
        Assert.Null(focus.StatementId);

        cut.Find("[data-config-row][data-stmt-id='1']").Click();
        Assert.Equal(1, focus.StatementId);
        Assert.Equal(run.RunId, focus.RunId);
    }

    /// <summary>
    /// Removal per kind: deletes the whole row, removes the `Screenshot`, deletes the whole set. The destination of rows and sets is the current set, and that of a `Screenshot` is the project (no confirmation).
    /// Expressions are not items, so they are not removed here (they are removed in tier 2 of the row and in the expression list of Values).
    /// </summary>
    /// <remarks>**List every kind**. If one is left out, it goes unnoticed even if that kind alone calls the removal of another kind.</remarks>
    [Fact]
    public void Remove_ShouldRequestRemoval_ForEachKind()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var row = Row(ProjectKey, 0, "x") with { Wait = Timeout.InfiniteTimeSpan };
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe", row)], "probe", [new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process)]));
        requests.Rows[("probe", ProjectKey, 0)] = row;
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        Assert.Empty(cut.FindAll("[data-config-kind=expression]"));
        cut.Find($"{ScreenItem} [data-config-action=more]").Click();
        surface.Find("[data-operation=removeScreenshot]").Click();
        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        // The stand-in store does not rewrite the intent, so the row still has expressions and the set still has content. Go through the confirm popover (all from the `⋯` menus).
        cut.Find($"{RowItem} [data-config-action=more]").Click();
        surface.Find("[data-operation=removeAllFromStatement]").Click();
        surface.Find("[data-operation-confirm-choice=remove]").Click();
        cut.Find($"{SetItem}[data-set-id='probe'] [data-config-action=more]").Click();
        surface.Find("[data-operation=deleteSet]").Click();
        surface.Find("[data-operation-confirm-choice=remove]").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(
                [ObservationConfigurationOperation.RemoveScreenshot, ObservationConfigurationOperation.UpdateRow, ObservationConfigurationOperation.RemoveSet],
                requests.ObservationConfigurationCalls.Select(call => call.Operation));
            Assert.Equal([string.Empty, "probe", "probe"], requests.ObservationConfigurationCalls.Select(call => call.SetId));
            Assert.Equal(ProjectKey, requests.ObservationConfigurationCalls[0].ProjectStableKey);
            // Deleting a row deletes the whole row regardless of what is left on it (expressions, wait).
            Assert.Null(requests.ObservationConfigurationCalls[1].Row);
        }, UnitTimeouts.Hang);
    }

    /// <summary>`⋯` of a row and right-click open the operation menu of the statement at the clicked point (the same menu). A row has no delete button (remove / delete are in the menu). <c>OperationSurfacePaneTests</c> covers the items and execution.</summary>
    [Fact]
    public void RowMore_AndRightClick_ShouldOpenTheSameStatementMenu_AtThePoint()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0, "x", "y"), WaitRow(ProjectKey, 1, Timeout.InfiniteTimeSpan)));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        List<string?> Operations() => [.. surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation"))];

        Assert.Empty(cut.FindAll($"{RowItem} [data-config-action=remove]"));
        cut.Find($"{RowItem}[data-stmt-id='1'] [data-config-action=more]").Click(new MouseEventArgs { ClientX = 200, ClientY = 90 });
        Assert.Contains("left: 200px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        var fromMore = Operations();
        Assert.Contains("removeWaitpoint", fromMore);
        Assert.DoesNotContain("removeTracepoint", fromMore);
        surface.Find(".popover-catcher").Click();
        Assert.Empty(surface.FindAll("[data-operation-menu]"));

        cut.Find($"{RowItem}[data-stmt-id='1']").ContextMenu(new MouseEventArgs { ClientX = 210, ClientY = 95 });
        Assert.Contains("left: 210px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(fromMore, Operations());
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// When the rows have keyboard focus, keys act on the selected row (the row of the focused statement): Delete = delete the row (confirms only for a row with expressions), F2 = edit the note in place,
    /// Shift+F10 = menu. Does nothing if there is no selected row.
    /// </summary>
    [Fact]
    public void Keys_ShouldActOnTheSelectedRow_DeleteRemoves_F2EditsTheNote_ShiftF10OpensTheMenu()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0, "x"), WaitRow(ProjectKey, 1, Timeout.InfiniteTimeSpan)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        var route = cut.Find("[data-route]");
        Assert.True(route.HasAttribute("data-op-keys"));

        route.KeyDown(new KeyboardEventArgs { Key = "Delete" });
        Assert.Empty(requests.ObservationConfigurationCalls);

        // A row with only a wait: deleted without confirmation.
        cut.Find($"{RowItem}[data-stmt-id='1']").Click();
        cut.Find("[data-route]").KeyDown(new KeyboardEventArgs { Key = "Delete" });
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal(((int?)1, (ObservationSetRow?)null), (call.StatementId, call.Row));
        }, UnitTimeouts.Hang);

        // A row with expressions: deleted after confirmation.
        cut.Find($"{RowItem}[data-stmt-id='0']").Click();
        cut.Find("[data-route]").KeyDown(new KeyboardEventArgs { Key = "Delete" });
        cut.WaitForAssertion(() => Assert.Contains("1 watch expression", surface.Find("[data-operation-confirm]").TextContent), UnitTimeouts.Hang);
        Assert.Single(requests.ObservationConfigurationCalls);
        surface.Find("[data-operation-confirm]").KeyDown("Escape");

        cut.Find("[data-route]").KeyDown(new KeyboardEventArgs { Key = "F10", ShiftKey = true });
        cut.WaitForAssertion(() => Assert.NotEmpty(surface.FindAll("[data-operation=removeTracepoint]")), UnitTimeouts.Hang);
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-route]").KeyDown(new KeyboardEventArgs { Key = "F2" });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"{RowItem}[data-stmt-id='0'] [data-note-input]")), UnitTimeouts.Hang);
        Assert.Single(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// The value recording slot of a row is the same as the gutter slot: a click on an empty slot places a value recording that is on (the wait remains), and a click on the mark removes it (not an on / off switch). A click does not jump.
    /// </summary>
    [Fact]
    public void TraceFrame_ShouldPlaceAndRemoveTheTrace_LikeTheGutter()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        var row = WaitRow(ProjectKey, 0, TimeSpan.FromMilliseconds(700));
        store.ObservationConfiguration = StateOf(Default(row));
        requests.Rows[(ObservationSet.DefaultId, ProjectKey, 0)] = row;
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        Assert.Equal("none", cut.Find(RowItem).GetAttribute("data-trace"));

        cut.Find($"{RowItem} [data-row-frame=trace]").Click();
        var traced = row with { Trace = TraceIntent.On };
        cut.WaitForAssertion(() => Assert.Equal(traced, Assert.Single(requests.ObservationConfigurationCalls).Row), UnitTimeouts.Hang);

        store.ObservationConfiguration = StateOf(Default(traced));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Equal("on", cut.Find(RowItem).GetAttribute("data-trace")), UnitTimeouts.Hang);
        cut.Find($"{RowItem} [data-row-frame=trace]").Click();
        cut.WaitForAssertion(() => Assert.Equal(row, requests.ObservationConfigurationCalls[^1].Row), UnitTimeouts.Hang);
        Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
        Assert.Null(focus.StatementId);
    }

    /// <summary>A click on the mark of a value recording that has expressions confirms in a nearby popover before requesting (the same as the gutter. The expressions someone wrote disappear with it).</summary>
    [Fact]
    public void TraceFrame_ShouldConfirm_BeforeRemovingATraceWithExpressions()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var row = Row(ProjectKey, 0, "x", "y");
        store.ObservationConfiguration = StateOf(Default(row));
        requests.Rows[(ObservationSet.DefaultId, ProjectKey, 0)] = row;
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{RowItem} [data-row-frame=trace]").Click(new MouseEventArgs { ClientX = 30, ClientY = 60 });

        Assert.Contains("left: 30px", surface.Find("[data-operation-confirm=removeTracepoint]").GetAttribute("style"));
        Assert.Empty(requests.ObservationConfigurationCalls);
        surface.Find("[data-operation-confirm-choice=remove]").Click();
        cut.WaitForAssertion(() => Assert.Null(Assert.Single(requests.ObservationConfigurationCalls).Row), UnitTimeouts.Hang);
    }

    /// <summary>A click on the empty wait slot of a row places a wait with the initial length (500 ms), and then shows the length popover at the clicked point (the same as the gutter). A click on the mark removes it (the popover is not shown).</summary>
    [Fact]
    public void WaitFrame_ShouldPlaceTheInitialWait_ThenOfferTheLength()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var row = Row(ProjectKey, 0);
        store.ObservationConfiguration = StateOf(Default(row));
        requests.Rows[(ObservationSet.DefaultId, ProjectKey, 0)] = row;
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{RowItem} [data-row-frame=wait]").Click(new MouseEventArgs { ClientX = 40, ClientY = 70 });
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(TimeSpan.FromMilliseconds(500), Assert.Single(requests.ObservationConfigurationCalls).Row!.Wait);
            Assert.Contains("left: 40px", surface.Find("[data-operation-wait]").GetAttribute("style"));
        }, UnitTimeouts.Hang);
        surface.Find("[data-operation-wait]").KeyDown("Escape");

        var waiting = row with { Wait = Timeout.InfiniteTimeSpan };
        store.ObservationConfiguration = StateOf(Default(waiting));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find($"{RowItem} [data-row-frame=wait]").GetAttribute("data-frame-placed")), UnitTimeouts.Hang);
        cut.Find($"{RowItem} [data-row-frame=wait]").Click();
        cut.WaitForAssertion(() => Assert.Equal(row, requests.ObservationConfigurationCalls[^1].Row), UnitTimeouts.Hang);
        Assert.Empty(surface.FindAll("[data-operation-wait]"));
    }

    /// <summary>Right-click on the value recording / wait mark of a row opens the menu of that target (1 section, without a heading). Not the menu of the statement.</summary>
    [Fact]
    public void FrameRightClick_ShouldOpenThatTargetsMenu()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0, "x") with { Wait = Timeout.InfiniteTimeSpan }));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        List<string?> Operations() => [.. surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation"))];

        cut.Find($"{RowItem} [data-row-frame=trace]").ContextMenu(new MouseEventArgs { ClientX = 20, ClientY = 50 });
        Assert.Equal(["watch", "skipLocals", "turnTracepointOff", "removeTracepoint"], Operations());
        Assert.Empty(surface.FindAll("[data-operation-section-heading]"));
        surface.Find(".popover-catcher").Click();

        cut.Find($"{RowItem} [data-row-frame=wait]").ContextMenu(new MouseEventArgs { ClientX = 20, ClientY = 50 });
        Assert.Equal(["waitLength", "removeWaitpoint"], Operations());
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    [Fact]
    public void RowOperation_ShouldShowPending_WhileInFlight()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var pending = new TaskCompletionSource<ObservationConfigurationAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.ObservationConfigurationHandler = _ => pending.Task;
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0)));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        // For a rewrite requested from the `⋯` menu of the row too, the row is pending while waiting for the reply.
        cut.Find($"{RowItem} [data-config-action=more]").Click();
        surface.Find("[data-operation=turnTracepointOff]").Click();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(RowItem).GetAttribute("data-pending")), UnitTimeouts.Hang);
        Assert.Single(requests.ObservationConfigurationCalls);

        pending.SetResult(ObservationConfigurationAcceptance.Accepted(2, []));
        cut.WaitForAssertion(() => Assert.Null(cut.Find(RowItem).GetAttribute("data-pending")), UnitTimeouts.Hang);
    }

    /// <summary>If the request did not get through (an exception), the requestFailed notice bar is shown (local to this pane). It disappears on the next request.</summary>
    [Fact]
    public void Frame_ShouldShowRequestFailed_WhenTheRequestThrows()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        requests.ObservationConfigurationHandler = _ => Task.FromException<ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0), Row(ProjectKey, 1)));
        var cut = context.Render<ObservationSetsPane>();

        cut.Find($"{RowItem}[data-stmt-id='0'] [data-row-frame=trace]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='requestFailed']").TextContent), UnitTimeouts.Hang);

        requests.ObservationConfigurationHandler = _ => Task.FromResult(ObservationConfigurationAcceptance.Accepted(2, []));
        cut.Find($"{RowItem}[data-stmt-id='1'] [data-row-frame=trace]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice='requestFailed']")), UnitTimeouts.Hang);
    }

    /// <summary>The bar at the top: a persistence failure (state kind. Disappears when the fact changes). Without an output destination, one phrase in the header. The intent is shown even without a run.</summary>
    [Fact]
    public void Header_ShouldShowPersistenceFailure_AndOutputAvailability()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.RtdRoot = RtdRootState.Unavailable;
        store.ObservationConfiguration = StateOf(Default(Row(ProjectKey, 0)))
            .WithPersistence(new ObservationConfigurationPersistenceState(null, new ObservationConfigurationPersistenceFailure(ObservationConfigurationPersistenceFailureKind.Load, "bad json", DateTimeOffset.UnixEpoch)));
        var cut = context.Render<ObservationSetsPane>();

        var pane = cut.Find("[data-pane-content=ObservationSets]");
        Assert.Equal("unavailable", pane.GetAttribute("data-rtd-root"));
        Assert.NotEmpty(cut.FindAll("[data-rtd-root-note]"));
        Assert.Contains("bad json", cut.Find("[data-notice='persistenceLoadFailed']").TextContent);
        Assert.Equal(["set", "row"], cut.FindAll("[data-config-row]").Select(item => item.GetAttribute("data-config-kind")));

        store.ObservationConfiguration = store.ObservationConfiguration.WithPersistence(ObservationConfigurationPersistenceState.Disabled);
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice]")), UnitTimeouts.Hang);
    }

    private static FocusState Focus(BunitContext context) => context.Services.GetRequiredService<FocusState>();
}
