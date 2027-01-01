using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;

using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>Locks in Inspect (live evaluation) of Values with a stub of the command entry. For the display of recorded values, see <c>ValuesPaneTests</c>.</summary>
public sealed class ValuesPaneInspectTests
{
    /// <summary>
    /// Opening a recorded Object does not go to read, and only the "read members now" boundary row appears. Opening the boundary row Inspects,
    /// and the children of the response go under the boundary. The LIVE mark is only on the boundary row, and the rows below have the read time in the hover. Sends once per expression.
    /// </summary>
    [Fact]
    public void ExpandingRecordedRoot_ShouldShowLiveBoundary_AndInspectOnlyWhenTheBoundaryOpens()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        var run = RecordedRun(store, focus);
        var pending = StubDebuggerRequests.Pending();
        commands.Handler = call => pending.Task;
        var cut = context.Render<ValuesPane>();

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        var boundary = cut.Find("[data-var-group=live-boundary]");
        Assert.Equal("1", boundary.GetAttribute("data-depth"));
        Assert.Null(boundary.GetAttribute("data-var-expr"));
        Assert.Empty(commands.Calls);

        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();

        // While sending: the status row appears, and repeated clicks do not send a second time (the expansion opens / closes).
        var call = Assert.Single(commands.Calls);
        Assert.Equal((run.RunId, run.Projects.Single().BuildId, 0, "order"), (call.RunId, call.BuildId, call.StatementId, call.Expression));
        cut.WaitForAssertion(() => Assert.Equal("pending", cut.Find("[data-inspect-status]").GetAttribute("data-inspect-status")), UnitTimeouts.Hang);

        pending.SetResult(StubDebuggerRequests.Success(call, [new VariableNode("Id", "System.Int32", "42", VariableKind.Primitive, [])]));
        cut.WaitForAssertion(
            () =>
            {
                var child = cut.Find("[data-var-expr='order.Id']");
                Assert.Equal("live", child.GetAttribute("data-source"));
                Assert.Equal("2", child.GetAttribute("data-depth"));
                Assert.Equal("recorded", cut.Find("[data-var-expr='order']").GetAttribute("data-source"));
                Assert.Empty(child.QuerySelectorAll("[data-live]"));
                Assert.Contains("evaluated at", child.GetAttribute("title"));
                // The boundary row has the mark for values read now (not a badge), and the read time after the text with `·`.
                var boundaryRow = cut.Find("[data-var-group=live-boundary]");
                Assert.Equal("read", boundaryRow.QuerySelector("[data-live] [data-mark]")!.GetAttribute("data-mark"));
                Assert.StartsWith("· ", boundaryRow.QuerySelector("[data-read-at]")!.TextContent);
                Assert.Empty(cut.FindAll("[data-badge]"));
                Assert.Empty(cut.FindAll("[data-inspect-status]"));
            },
            UnitTimeouts.Hang);
        Assert.Single(commands.Calls);
    }

    /// <summary>A failure response shows the reason directly under the boundary row (CacheMiss is not an error but "nothing to evaluate"). A click on a row selects its expression, and the boundary row cannot be selected.</summary>
    [Fact]
    public void FailedInspect_ShouldShowStatusRow_AndRowClickSelectsExpression()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(StubDebuggerRequests.Status(call, InspectResponseStatus.CacheMiss));
        var cut = context.Render<ValuesPane>();

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Equal("failed", cut.Find("[data-inspect-status]").GetAttribute("data-inspect-status")), UnitTimeouts.Hang);
        cut.Find("[data-var-group=live-boundary]").Click();
        Assert.Equal(string.Empty, cut.Find("[data-inspect-expression]").GetAttribute("data-inspect-expression"));
        Assert.Contains("tracepoint", cut.Find("[data-inspect-status]").TextContent, StringComparison.OrdinalIgnoreCase);

        cut.Find("[data-var-expr='order']").Click();
        cut.WaitForAssertion(() => Assert.Equal("order", cut.Find("[data-inspect-expression]").GetAttribute("data-inspect-expression")), UnitTimeouts.Hang);
        Assert.Equal("true", cut.Find("[data-var-expr='order']").GetAttribute("data-selected"));
    }

    /// <summary>A free expression goes to the end of the tree (after the Locals group) as a live root (`data-origin` is inspect), and becomes the selected expression. When the statement of the Focus changes, the live result is discarded.</summary>
    [Fact]
    public void FreeExpression_ShouldAppendLiveRoot_AndBeDroppedWhenFocusChanges()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(StubDebuggerRequests.Success(call, [new VariableNode("Name", "System.String", "\"a\"", VariableKind.String, [])]));
        var cut = context.Render<ValuesPane>();

        cut.Find("[data-inspect-input]").Input("order.Items[0]");
        cut.Find("[data-inspect-form]").Submit();

        cut.WaitForAssertion(
            () =>
            {
                var root = cut.Find("[data-var-expr='order.Items[0]']");
                Assert.Equal("live", root.GetAttribute("data-source"));
                Assert.Equal("0", root.GetAttribute("data-depth"));
                Assert.Equal("inspect", root.GetAttribute("data-origin"));
                Assert.Equal("order.Items[0]", cut.FindAll("[data-depth='0']")[^1].GetAttribute("data-var-expr"));

                // Free expressions are shown in the third group Inspect (after the 2 groups of recorded values; the heading appears only when there are free expressions).
                Assert.Equal(["watch", "locals", "inspect"], cut.FindAll("[data-var-group-head]").Select(head => head.GetAttribute("data-var-group-head")));
                Assert.Equal("1", cut.Find("[data-var-group-head=inspect] .var-group-count").TextContent);
                Assert.All(cut.FindAll("[data-var-group-head] .var-group-name"), name => Assert.NotEmpty(name.GetAttribute("title")!));
                Assert.NotEmpty(cut.Find("[data-inspect-submit]").GetAttribute("title")!);
                Assert.Equal("read", root.QuerySelector("[data-live] [data-mark]")!.GetAttribute("data-mark"));
                Assert.Equal("live", cut.Find("[data-var-expr='order.Items[0].Name']").GetAttribute("data-source"));
                Assert.Equal("order.Items[0]", cut.Find("[data-inspect-expression]").GetAttribute("data-inspect-expression"));
            },
            UnitTimeouts.Hang);
        Assert.Equal("order.Items[0]", Assert.Single(commands.Calls).Expression);

        // Moving to statement 1 (not hit yet) removes the whole tree, and the live result and selection are not carried over after coming back.
        focus.SelectStatement(1);
        cut.WaitForAssertion(() => Assert.Equal("noHit", cut.Find("[data-pane-content=Values]").GetAttribute("data-values-state")), UnitTimeouts.Hang);
        focus.SelectStatement(0);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("recorded", cut.Find("[data-pane-content=Values]").GetAttribute("data-values-state"));
                Assert.Empty(cut.FindAll("[data-source='live']"));
                Assert.Equal(string.Empty, cut.Find("[data-inspect-expression]").GetAttribute("data-inspect-expression"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>An entry of read values (root of a free expression, boundary row) adds the evaluation time only when the response has it (the hover tells what is not included).</summary>
    [Fact]
    public void InspectResult_ShouldShowTheEvaluationTime_OnlyWhenTheResponseHasIt()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(call.Expression == "order.Total"
            ? StubDebuggerRequests.Success(call, []) with { ElapsedMicros = 1_234 }
            : StubDebuggerRequests.Success(call, [new VariableNode("Id", "System.Int32", "42", VariableKind.Primitive, [])]));
        var cut = context.Render<ValuesPane>();

        cut.Find("[data-inspect-input]").Input("order.Total");
        cut.Find("[data-inspect-form]").Submit();
        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var elapsed = cut.Find("[data-var-expr='order.Total'] [data-elapsed-micros]");
                Assert.Equal("1234", elapsed.GetAttribute("data-elapsed-micros"));
                Assert.Contains("not included", elapsed.GetAttribute("title"));
                Assert.NotNull(cut.Find("[data-var-group=live-boundary] [data-read-at]"));
                Assert.Empty(cut.FindAll("[data-var-group=live-boundary] [data-elapsed-micros]"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>An ended run cannot evaluate: the Inspect button and the boundary row are disabled (the hover of the boundary row tells the reason), and recorded values stay. The field can be typed in, for adding to Watch.</summary>
    [Fact]
    public void TerminatedRun_ShouldDisableInspect_AndKeepRecordedValues()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        var run = RecordedRun(store, focus);
        run.MarkTerminated();
        var cut = context.Render<ValuesPane>();

        var pane = cut.Find("[data-pane-content=Values]");
        Assert.Equal("false", pane.GetAttribute("data-inspect-enabled"));
        Assert.True(cut.Find("[data-inspect-submit]").HasAttribute("disabled"));
        Assert.False(cut.Find("[data-inspect-input]").HasAttribute("disabled"));
        Assert.NotEmpty(cut.FindAll("[data-inspect-note]"));
        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        var boundary = cut.Find("[data-var-group=live-boundary]");
        Assert.True(boundary.QuerySelector("[data-row-action=expand]")!.HasAttribute("disabled"));
        Assert.Contains("ended", boundary.GetAttribute("title"));
        Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
        Assert.Empty(commands.Calls);
    }

    /// <summary>
    /// The `⋯` menu of a row read later has `Add to watch`, and clicking it adds the expression to the Watch Expressions (the menu of a Locals variable itself has it too).
    /// The boundary row is not a value, so it has no `⋯`.
    /// </summary>
    [Fact]
    public void AddToWatch_OnALiveRow_ShouldAddItsExpression()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(StubDebuggerRequests.Success(call, [new VariableNode("Cookies", "Cookies", "<get threw ObjectDisposedException>", VariableKind.Object, [])]));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order.Cookies'] [data-row-action=more]")), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-var-group=live-boundary] [data-row-action=more]"));
        Assert.Null(cut.Find("[data-var-group=live-boundary]").GetAttribute("data-op-target"));
        Assert.Contains("Add to watch", cut.Find("[data-var-expr='order.Cookies']").GetAttribute("title"));

        cut.Find("[data-var-expr='order'] > [data-row-action=more]").Click();
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-var-expr='order.Cookies'] [data-row-action=more]").Click();
        Assert.Equal(["addValueToWatch", "copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(() => Assert.Equal(["order.Cookies"], Assert.Single(commands.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>
    /// "Reread" of the boundary row, and closing and reopening the boundary row, reread the present value. Both discard the read values of the rows opened under the boundary and close them
    /// (old and new values are not mixed in the tree). A boundary row not read yet has no "reread".
    /// </summary>
    [Fact]
    public void LiveBoundary_ShouldReadAgain_OnRereadAndOnReopen()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        var reads = 0;
        commands.Handler = call => Task.FromResult(call.Expression == "order"
            ? StubDebuggerRequests.Success(call, [new VariableNode("Id", "System.Int32", (++reads).ToString(), VariableKind.Primitive, []), new VariableNode("Item", "Item", "{Item}", VariableKind.Object, [])])
            : StubDebuggerRequests.Success(call, [new VariableNode("Name", "System.String", "\"a\"", VariableKind.String, [])]));
        var cut = context.Render<ValuesPane>();

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        Assert.Empty(cut.FindAll("[data-row-action=reread]"));
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("[data-var-expr='order.Id'] .var-summary").TextContent), UnitTimeouts.Hang);
        cut.Find("[data-var-expr='order.Item'] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order.Item.Name']")), UnitTimeouts.Hang);

        cut.Find("[data-row-action=reread]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("2", cut.Find("[data-var-expr='order.Id'] .var-summary").TextContent);
                Assert.Equal("false", cut.Find("[data-var-expr='order.Item']").GetAttribute("data-expanded"));
                Assert.Empty(cut.FindAll("[data-var-expr='order.Item.Name']"));
            },
            UnitTimeouts.Hang);

        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        Assert.Empty(cut.FindAll("[data-var-expr='order.Id']"));
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Equal("3", cut.Find("[data-var-expr='order.Id'] .var-summary").TextContent), UnitTimeouts.Hang);
        Assert.Equal(["order", "order.Item", "order", "order"], commands.Calls.Select(call => call.Expression));
    }

    /// <summary>
    /// An expression does not go under a variable even if it starts with the variable name, and is shown by its short name in the `Watch` group at the start of the root level. There is one expression mark, on the `Watch` heading, not on rows.
    /// Then the `Locals` heading and the variables of the statement. Headings have the count. Every root row reserves the place of the mark (aligns the names).
    /// Opening a variable does not put expressions in it (it is a recorded value, so it does not go to read).
    /// </summary>
    [Fact]
    public void WatchExpressions_ShouldBeTheLeadingGroup_UnderAWatchHeadWithTheExpressionMark()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithBinding(
                ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Total"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Id"))
            .WithLatestHit(
                0,
                [new VariableNode("order", "Order", "{Order}", VariableKind.Object, [])],
                [
                    new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, []),
                    new VariableNode("order.Id", "System.Int32", "7", VariableKind.Primitive, []),
                ])
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        focus.SelectStatement(0);
        var cut = context.Render<ValuesPane>();

        Assert.Equal(["order.Total", "order.Id", "order"], cut.FindAll("[data-depth='0']").Select(row => row.GetAttribute("data-var-name")));
        Assert.Equal(["watch-expression", "watch-expression", "local"], cut.FindAll("[data-depth='0']").Select(row => row.GetAttribute("data-origin")));
        Assert.Equal("order.Total", cut.Find("[data-var-expr='order.Total'] .var-name").TextContent);
        Assert.Equal(3, cut.FindAll("[data-depth='0'] > .var-mark").Count);
        Assert.Empty(cut.FindAll(".var-row [data-mark]"));
        var heads = cut.FindAll("[data-var-group-head]");
        Assert.Equal(["watch", "locals"], heads.Select(head => head.GetAttribute("data-var-group-head")));
        Assert.Equal(
            [("Watch", "2"), ("Locals", "1")],
            heads.Select(head => (head.QuerySelector(".var-group-name")!.TextContent, head.QuerySelector(".var-group-count")!.TextContent)));
        Assert.Equal("expression", Assert.Single(heads[0].QuerySelectorAll("[data-mark]")).GetAttribute("data-mark"));
        Assert.Empty(heads[1].QuerySelectorAll("[data-mark]"));
        Assert.Empty(cut.FindAll("[data-watch-empty]"));

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();

        Assert.Equal(["order.Total", "order.Id", "order", "Read members now"], cut.FindAll("[data-var-name]").Select(row => row.GetAttribute("data-var-name")));
        var total = cut.Find("[data-var-expr='order.Total']");
        Assert.Equal(("watch-expression", "recorded", "0"), (total.GetAttribute("data-origin"), total.GetAttribute("data-source"), total.GetAttribute("data-depth")));
        Assert.Equal("expression", total.GetAttribute("data-op-target"));
        Assert.Empty(commands.Calls);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out StubDebuggerRequests commands)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton(TimeProvider.System);
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        commands = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        return context;
    }

    /// <summary>Statement 0 has recorded values (`order` = an Object without children, `count`), and statement 1 is not hit yet. The Focus is on statement 0.</summary>
    private static RunState RecordedRun(StubObservationState store, FocusState focus)
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithStatement(fileIndex: 0, startLine: 5, endLine: 5)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 1))
            .WithLatestValue(0, new VariableNode("order", "Order", "{Order}", VariableKind.Object, []), new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, []))
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        focus.SelectStatement(0);
        return run;
    }
}
