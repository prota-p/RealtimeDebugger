using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.Values.ValuesPaneWatchHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>
/// Adding, removing, and editing Watch Expressions from Values (unit tests): `Watch` of the field → the input to the request entry, pending, the notice bar for duplicate / rejected / not arrived, the menu of an expression row (`⋯` and right-click), editing in place, and the mark of a node rejected by compile.
/// The rules themselves belong to <c>WatchExpressionPromotionTests</c> and <c>ValuesProjectionTests</c>.
/// </summary>
public sealed class ValuesPaneWatchTests
{
    /// <summary>Cannot be clicked until an expression is typed. Once typed, creates it in the current set along with the row of the statement of the Focus (recording and expression in one operation).</summary>
    [Fact]
    public void WatchDraft_ShouldCreateATracingRowWithTheExpression_WhenTheStatementHasNone()
    {
        using var context = CreateContext(out var requests, out _, out var focus);
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        Assert.True(cut.Find("[data-watch-draft]").HasAttribute("disabled"));

        cut.Find("[data-inspect-input]").Input("order.Total");
        Assert.False(cut.Find("[data-watch-draft]").HasAttribute("disabled"));
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal((ObservationConfigurationOperation.UpdateRow, ObservationSet.DefaultId, "src/App", (int?)0), (call.Operation, call.SetId, call.ProjectStableKey, call.StatementId));
                Assert.True(call.Row!.IsTracing);
                Assert.Equal(["order.Total"], call.Row.Expressions);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>The destination is the current set: if another set is current, adds to that set.</summary>
    [Fact]
    public void WatchDraft_ShouldGoToTheCurrentSet()
    {
        using var context = CreateContext(out var requests, out var store, out var focus);
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets([ObservationSet.Empty("probe")], "probe")));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        cut.Find("[data-inspect-input]").Input("order.Total");
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal((ObservationConfigurationOperation.UpdateRow, "probe", (int?)0), (call.Operation, call.SetId, call.StatementId));
                Assert.Equal(["order.Total"], call.Row!.Expressions);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>If there is a row, adds after the expressions of that row (keeps the present expressions and wait).</summary>
    [Fact]
    public void WatchDraft_ShouldAppendTheExpression_ToTheExistingRow()
    {
        using var context = CreateContext(out var requests, out var store, out var focus);
        var existing = Row("src/App", 0, "count") with { Wait = Timeout.InfiniteTimeSpan };
        store.ObservationConfiguration = StateOf(Default(existing));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = existing;
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);

        WaitForTree(cut);
        cut.Find("[data-inspect-input]").Input("order.Total");
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal(ObservationConfigurationOperation.UpdateRow, call.Operation);
                Assert.Equal(["count", "order.Total"], call.Row!.Expressions);
                Assert.Equal(Timeout.InfiniteTimeSpan, call.Row.Wait);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>If the same expression is already recorded in the row of the current set, requests nothing and shows the local notice bar of this pane.</summary>
    [Fact]
    public void WatchDraft_ShouldShowDuplicateNotice_WithoutRequesting()
    {
        using var context = CreateContext(out var requests, out var store, out var focus);
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "order.Total")));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);

        WaitForTree(cut);
        cut.Find("[data-inspect-input]").Input("order.Total");
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='watchExpressionDuplicate']").TextContent), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>The button has data-pending only while requesting. It disappears when the response returns (the display is not anticipated from the acceptance).</summary>
    [Fact]
    public void WatchDraft_ShouldShowPending_WhileTheRequestIsInFlight()
    {
        using var context = CreateContext(out var requests, out _, out var focus);
        var pending = new TaskCompletionSource<ObservationConfigurationAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.ObservationConfigurationHandler = _ => pending.Task;
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);

        WaitForTree(cut);
        cut.Find("[data-inspect-input]").Input("order.Total");
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-watch-draft]").GetAttribute("data-pending")), UnitTimeouts.Hang);
        Assert.Single(requests.ObservationConfigurationCalls);

        pending.SetResult(ObservationConfigurationAcceptance.Accepted(1, []));
        cut.WaitForAssertion(() => Assert.Null(cut.Find("[data-watch-draft]").GetAttribute("data-pending")), UnitTimeouts.Hang);
    }

    /// <summary>If the request did not arrive (an exception), the requestFailed notice bar. The pane does not crash.</summary>
    [Fact]
    public void WatchDraft_ShouldShowRequestFailed_WhenTheRequestThrows()
    {
        using var context = CreateContext(out var requests, out _, out var focus);
        requests.ObservationConfigurationHandler = _ => Task.FromException<ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);

        WaitForTree(cut);
        cut.Find("[data-inspect-input]").Input("order.Total");
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='requestFailed']").TextContent), UnitTimeouts.Hang);
        Assert.Null(cut.Find("[data-watch-draft]").GetAttribute("data-pending"));
    }

    /// <summary>The rejection of a configuration operation comes from a Notice (copy in the store), not from the response. Only those addressed to the project of the Focus with the same Revision as now.</summary>
    [Fact]
    public void RejectionNotice_ShouldComeFromStore_ForTheFocusedProject()
    {
        using var context = CreateContext(out _, out var store, out var focus);
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice]")), UnitTimeouts.Hang);

        store.NoticeList.Add(Rejected(1, "src/Other", revision: 0, "InvalidStatementId at sets['default'].rows[0]"));
        store.NoticeList.Add(Rejected(2, "src/App", revision: 0, "MissingExpression at sets['default'].rows[0].expressions[0]"));
        store.Raise(new ObservationChange(ObservationChangeKind.NoticeReported, Guid.Empty));

        cut.WaitForAssertion(
            () =>
            {
                var notice = cut.Find("[data-notice='observationConfigurationRejected']");
                Assert.Contains("expressions[0]", notice.TextContent);
                Assert.DoesNotContain("src/Other", notice.GetAttribute("title"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>A Watch Expression rejected by compile is shown as a node without a value (`data-feedback` is the status in camelCase). It cannot be expanded.</summary>
    [Fact]
    public void RejectedWatchExpression_ShouldRenderAsAMarkedNode()
    {
        using var context = CreateContext(out _, out _, out var focus, builder => builder
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "bogus("))
            .WithCompilationFeedback(new TraceValueExpressionCompilationResult(0, "bogus(", TraceValueExpressionCompilationStatus.ParseError, "unexpected end of expression")));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);

        cut.WaitForAssertion(
            () =>
            {
                var node = cut.Find("[data-var-expr='bogus(']");
                Assert.Equal("parseError", node.GetAttribute("data-feedback"));
                Assert.Contains("unexpected end of expression", node.GetAttribute("title"));
                Assert.Null(node.GetAttribute("data-expanded"));
            },
            UnitTimeouts.Hang);
        Assert.Null(cut.Find("[data-var-expr='order.Total']").GetAttribute("data-feedback"));
    }

    /// <summary>`Watch` of the field can be clicked even after the run ended (adds for the next run). Only Inspect can no longer be clicked. After adding, the field returns to empty.</summary>
    [Fact]
    public void WatchDraft_ShouldStillWork_AfterTheRunEnded()
    {
        using var context = CreateContext(out var requests, out var store, out var focus);
        store.Runs.Single().MarkTerminated();
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        cut.Find("[data-inspect-input]").Input("order.Total");
        Assert.True(cut.Find("[data-inspect-submit]").HasAttribute("disabled"));
        cut.Find("[data-watch-draft]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["order.Total"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
        Assert.Equal(string.Empty, cut.Find("[data-inspect-input]").GetAttribute("value"));
    }

    /// <summary>Expression rows (Watch Expression roots) are all expressions of the current set, so they are expression targets (data-op-target) and have `⋯`. There is no `×` and no owner mark (◉ ○).</summary>
    [Fact]
    public void WatchExpressionRows_ShouldAllBeExpressionTargets_WithoutAnOwnerMark()
    {
        using var context = CreateContext(out _, out var store, out var focus, builder => builder
            .WithLatestHit(0, [], [new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, []), new VariableNode("order.Count", "System.Int32", "2", VariableKind.Primitive, [])])
            .WithBinding(
                ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Total"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Count")));
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "order.Total", "order.Count")));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);

        cut.WaitForAssertion(
            () =>
            {
                Assert.NotNull(cut.Find("[data-var-expr='order.Total'] [data-row-action=more]"));
                Assert.NotNull(cut.Find("[data-var-expr='order.Count'] [data-row-action=more]"));
            },
            UnitTimeouts.Hang);
        Assert.Equal("expression", cut.Find("[data-var-expr='order.Total']").GetAttribute("data-op-target"));
        Assert.Empty(cut.FindAll("[data-row-action=remove]"));
        Assert.Empty(cut.FindAll("[data-owner]"));
        Assert.DoesNotContain("◉", cut.Markup);
    }

    /// <summary>`⋯` and right-click on an expression row show the menu of that expression (`Edit…`, `Extent…`, `Copy`, `Remove`, followed by `Copy value` of the value section) at the click. `Remove` removes only that expression from the row of the current set (keeps the other expressions and the wait).</summary>
    [Fact]
    public void Remove_ShouldTakeTheExpressionOutOfTheCurrentSetRow_FromTheExpressionMenu()
    {
        using var context = CreateContext(out var requests, out var store, out var focus, OwnedTotal);
        var existing = Row("src/App", 0, "count", "order.Total") with { Wait = Timeout.InfiniteTimeSpan };
        store.ObservationConfiguration = StateOf(Default(existing));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = existing;
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        cut.Find("[data-var-expr='order.Total']").ContextMenu(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 150, ClientY = 70 });
        Assert.Contains("left: 150px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(["editExpression", "expressionExtent", "copyExpression", "removeExpression", "copyValue"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-var-expr='order.Total'] [data-row-action=more]").Click();
        surface.Find("[data-operation=removeExpression]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal((ObservationSet.DefaultId, (int?)0), (call.SetId, call.StatementId));
                Assert.Equal(["count"], call.Row!.Expressions);
                Assert.Equal(Timeout.InfiniteTimeSpan, call.Row.Wait);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Double-clicking the name edits it in place, and Enter replaces it (keeps the position in the order). Esc, and committing without a change, request nothing.</summary>
    [Fact]
    public void Edit_ShouldReplaceTheExpressionInPlace_AndEscapeCancels()
    {
        using var context = CreateContext(out var requests, out var store, out var focus, OwnedTotal);
        var existing = Row("src/App", 0, "order.Total", "count");
        store.ObservationConfiguration = StateOf(Default(existing));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = existing;
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        cut.Find("[data-var-expr='order.Total'] .var-name").DoubleClick();
        cut.Find("[data-row-edit]").KeyDown("Escape");
        Assert.Empty(cut.FindAll("[data-row-edit]"));

        cut.Find("[data-var-expr='order.Total'] .var-name").DoubleClick();
        cut.Find("[data-row-edit]").KeyDown("Enter");
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find("[data-var-expr='order.Total'] .var-name").DoubleClick();
        cut.Find("[data-row-edit]").Input("order.Subtotal");
        cut.Find("[data-row-edit]").KeyDown("Enter");

        cut.WaitForAssertion(() => Assert.Equal(["order.Subtotal", "count"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>`Edit…` in the expression menu starts editing in the name field without a popover (since the text is shown in the tree).</summary>
    [Fact]
    public void EditFromTheMenu_ShouldOpenTheNameField_NotAPopover()
    {
        using var context = CreateContext(out var requests, out var store, out var focus, OwnedTotal);
        var existing = Row("src/App", 0, "order.Total", "count");
        store.ObservationConfiguration = StateOf(Default(existing));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = existing;
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        cut.Find("[data-var-expr='order.Total'] [data-row-action=more]").Click();
        surface.Find("[data-operation=editExpression]").Click();

        Assert.Empty(surface.FindAll("[data-operation-input]"));
        cut.WaitForAssertion(() => Assert.Equal("order.Total", cut.Find("[data-var-expr='order.Total'] [data-row-edit]").GetAttribute("value")), UnitTimeouts.Hang);
        cut.Find("[data-row-edit]").Input("order.Subtotal");
        cut.Find("[data-row-edit]").KeyDown("Enter");
        cut.WaitForAssertion(() => Assert.Equal(["order.Subtotal", "count"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>
    /// The end of a value row has only `⋯` (no `Watch` button). Both a Locals variable itself (a root row) and its member rows have `Add to watch` in the menu, and clicking it adds the expression.
    /// Right-click shows the same menu.
    /// </summary>
    [Fact]
    public void LocalRowAndItsMembers_ShouldOfferAddToWatch()
    {
        using var context = CreateContext(out var requests, out _, out var focus, builder => builder
            .WithLatestValue(0, new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Total", "System.Decimal", "9.5", VariableKind.Primitive, [])])));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order']")), UnitTimeouts.Hang);

        Assert.Empty(cut.FindAll("[data-row-action=watch]"));
        cut.Find("[data-var-expr='order']").ContextMenu();
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.Find("[data-var-expr='order.Total']").ContextMenu();
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["order.Total"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>The menu of an expression row of the current set has the expression section (`Edit…`, `Extent…`, `Copy`, `Remove`) followed by the value section (`Copy value`). There are 2 sections, so headings are shown.</summary>
    [Fact]
    public void ExpressionRowMenu_ShouldFollowTheExpressionSection_WithAValueSection()
    {
        using var context = CreateContext(out _, out var store, out var focus, OwnedTotal);
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "order.Total")));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        cut.Find("[data-var-expr='order.Total'] [data-row-action=more]").Click();

        Assert.Equal(["expression", "value"], surface.FindAll("[data-operation-section]").Select(section => section.GetAttribute("data-operation-section")));
        Assert.Equal(2, surface.FindAll("[data-operation-section-heading]").Count);
        Assert.Equal(["editExpression", "expressionExtent", "copyExpression", "removeExpression", "copyValue"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
    }

    /// <summary>If the same expression got into the row of the current set before the click, `Add to watch` does not request, and the notice bar of this pane, where the menu was opened, says so (no popover is left).</summary>
    [Fact]
    public void AddToWatch_ShouldSayDuplicateInThePaneBand_WithoutRequesting()
    {
        using var context = CreateContext(out var requests, out var store, out var focus, builder => builder
            .WithLatestValue(0, new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Total", "System.Decimal", "9.5", VariableKind.Primitive, [])])));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order']")), UnitTimeouts.Hang);
        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.Find("[data-var-expr='order.Total']").ContextMenu(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 90, ClientY = 40 });

        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "order.Total")));
        surface.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='watchExpressionDuplicate']").TextContent), UnitTimeouts.Hang);
        Assert.Empty(requests.ObservationConfigurationCalls);
        Assert.Empty(surface.FindAll(".popover-card"));
    }

    /// <summary>
    /// The heading starts with the value recording mark (the heading is one hit; always filled), and has no heat bar (the bar means "the statement ran", not that a value arrived).
    /// The full text of the selected expression is shown as text, not in an input field.
    /// </summary>
    [Fact]
    public void Header_ShouldLeadWithTheTraceMark_WithoutAHeatBar_AndShowTheSelectedExpressionAsText()
    {
        using var context = CreateContext(out _, out _, out var focus);
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        Assert.Equal("trace", cut.Find(".values-header").FirstElementChild!.GetAttribute("data-mark"));
        Assert.Empty(cut.FindAll(".values-header [data-hit-ratio]"));
        Assert.Equal("on", cut.Find(".values-header > [data-mark=trace]").GetAttribute("data-mark-state"));
        cut.Find("[data-var-expr='order.Total']").Click();
        var selected = cut.Find("[data-inspect-expression]");
        Assert.Equal("order.Total", selected.GetAttribute("data-inspect-expression"));
        Assert.Empty(selected.QuerySelectorAll("input"));
    }

    private static Notice Rejected(long sequence, string projectStableKey, long revision, string detail) =>
        new(sequence, DateTimeOffset.UnixEpoch, NoticeKind.ObservationConfigurationRejected, null, null, projectStableKey, null, null, null, revision, detail);
}
