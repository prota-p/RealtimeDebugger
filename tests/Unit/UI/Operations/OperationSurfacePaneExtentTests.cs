using Bunit;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using static RealtimeDebugger.Tests.Unit.UI.Operations.OperationSurfacePaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>The popover for the extent of an expression (`Extent…`): the inputs `Elements`, `Depth`, `Chars`. Enter applies all 3 together to the current set, and the popover stays open.</summary>
public sealed class OperationSurfacePaneExtentTests
{
    /// <summary>
    /// The inputs show the current extent (a number equal to the default is empty, with the default number shown faintly). Enter writes the 3 together, and keeps the Step Limit and the other expressions.
    /// An input out of range has a red border, and Enter does not write it. `Summary only` clears all 3 and writes them.
    /// </summary>
    [Fact]
    public void Extent_ShouldWriteTheThreeNumbers_AndKeepThePopoverOpen()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var lines = new WatchExpression("order.Lines", Depth: 1, Elements: 10, Steps: 500);
        var row = Row(ProjectKey, 0) with { Trace = new TraceIntent(Enabled: true, [lines, new WatchExpression("order.Total")]) };
        Place(store, requests, row);
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, new ExpressionOperationTarget(Target, "order.Lines"));
        cut.Find("[data-operation=expressionExtent]").Click();

        Assert.Equal("order.Lines", cut.Find("[data-extent-popover] [data-extent-heading]").TextContent.Trim());
        Assert.Equal(
            [("elements", "10", "0"), ("depth", "1", "0"), ("chars", "", "256")],
            cut.FindAll("[data-extent-field]").Select(field => (field.GetAttribute("data-extent-field"), field.GetAttribute("value"), field.GetAttribute("placeholder"))));

        cut.Find("[data-extent-field=elements]").Input("5000");
        Assert.Equal("true", cut.Find("[data-extent-field=elements]").GetAttribute("aria-invalid"));
        cut.Find("[data-extent-field=elements]").KeyDown("Enter");
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find("[data-extent-field=elements]").Input("100");
        // A configuration change also arrives for other reasons (such as an application report). If the extent of the expression has not changed, the typed text remains.
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Equal("100", cut.Find("[data-extent-field=elements]").GetAttribute("value")), UnitTimeouts.Hang);
        cut.Find("[data-extent-field=chars]").Input("1,000");
        cut.Find("[data-extent-field=chars]").KeyDown("Enter");
        cut.WaitForAssertion(
            () => Assert.Equal(
                [new WatchExpression("order.Lines", Depth: 1, Elements: 100, Chars: 1000, Steps: 500), new WatchExpression("order.Total")],
                Assert.Single(requests.ObservationConfigurationCalls).Row!.Trace!.WatchExpressions),
            UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll("[data-extent-popover]"));

        cut.Find("[data-extent-summary-only]").Click();
        cut.WaitForAssertion(
            () => Assert.Equal(new WatchExpression("order.Lines", Steps: 500), requests.ObservationConfigurationCalls[^1].Row!.Trace!.WatchExpressions[0]),
            UnitTimeouts.Hang);
    }

    /// <summary>The extent popover opens one row below the point where the menu was opened (the edited row stays visible), and tells when the new extent is recorded. The menu itself stays at the point.</summary>
    [Fact]
    public void Extent_ShouldOpenOneRowBelowTheClickedPoint()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        Place(store, requests, Row(ProjectKey, 0) with { Trace = new TraceIntent(Enabled: true, [new WatchExpression("order.Lines")]) });
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenMenu(new ExpressionOperationTarget(Target, "order.Lines"), RequestOrigin.Values, 50, 60));
        cut.WaitForAssertion(() => Assert.Contains("left: 50px; top: 60px;", cut.Find("[data-operation-menu]").GetAttribute("style")), UnitTimeouts.Hang);
        cut.Find("[data-operation=expressionExtent]").Click();

        Assert.Contains("left: 50px; top: 78px;", cut.Find("[data-extent-popover]").GetAttribute("style"));
        Assert.Equal("Enter applies to the current set. Recorded from the next hit.", cut.Find(".extent-hint").TextContent);
    }

    /// <summary>An expression with a written extent has a mark on its row in the `Watch…` popover (the numbers are in the hover). An expression with the default extent has none.</summary>
    [Fact]
    public void Watch_ShouldMarkTheExpressionsThatRecordMoreThanTheSummary()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var target = WithLocals(store, "calc");
        Place(store, requests, Row(ProjectKey, 0) with { Trace = new TraceIntent(Enabled: true, [new WatchExpression("calc", Elements: 10, Depth: 1), new WatchExpression("status.Owner")]) });
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, target);
        cut.Find("[data-operation=watch]").Click();

        Assert.Contains("elements 10, depth 1", cut.Find("[data-watch-local=calc] [data-extent]").GetAttribute("title"));
        Assert.Empty(cut.FindAll("[data-watch-expression='status.Owner'] [data-extent]"));
    }
}
