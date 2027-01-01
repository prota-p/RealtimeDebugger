using Bunit;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using static RealtimeDebugger.Tests.Unit.UI.Operations.OperationSurfacePaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>The popover for choosing expressions (`Watch…`): checks on the names of the Locals of the statement, expressions that are not a single variable can only be removed, and the input for typing an expression. A click rewrites the row of the current set on the spot.</summary>
public sealed class OperationSurfacePaneWatchTests
{
    /// <summary>
    /// The popover is the heading `Watch` → the names of the Locals (the names in the Map. The same order as Values for a statement not hit yet, with `this` last) → expressions that are not a single variable → the input.
    /// A check means "the statement in the current set has an expression that is exactly that name". The popover is the same from `Watch…` in the value recording section and from the statement section.
    /// </summary>
    [Fact]
    public void Watch_ShouldListTheLocals_CheckedByTheExpressions_AndTheOtherExpressionsBelow()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var target = WithLocals(store, "this", "calc", "iteration");
        Place(store, requests, Row(ProjectKey, 0, "calc", "status.Detail.Owner"));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, target);
        cut.Find("[data-operation-section=tracepoint] [data-operation=watch]").Click();

        // The heading has the same form as a section of the operation menu (expression mark + name).
        Assert.Equal("Watch", cut.Find("[data-watch-popover] [data-watch-heading]").TextContent.Trim());
        Assert.Equal("expression", cut.Find("[data-watch-heading] [data-mark]").GetAttribute("data-mark"));
        Assert.Equal(
            [("calc", "true"), ("iteration", "false"), ("this", "false")],
            cut.FindAll("[data-watch-local]").Select(local => (local.GetAttribute("data-watch-local"), local.GetAttribute("data-selected"))));
        Assert.Equal(["status.Detail.Owner"], cut.FindAll("[data-watch-expression]").Select(row => row.GetAttribute("data-watch-expression")));
        Assert.NotNull(cut.Find("[data-watch-input]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>
    /// Check, remove, and Enter rewrite the row of the current set on the spot, and the popover stays open. The display changes only after the fact (the copy of the current set) comes back (it does not get ahead).
    /// The value recording remains even if all expressions are removed.
    /// </summary>
    [Fact]
    public void Watch_ShouldEditTheRowInPlace_AndShowTheResultOnlyWhenTheFactReturns()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var target = WithLocals(store, "calc", "iteration");
        Place(store, requests, Row(ProjectKey, 0, "calc", "status.Detail.Owner"));
        var cut = context.Render<OperationSurfacePane>();
        OpenOn(cut, operations, target);
        cut.Find("[data-operation=watch]").Click();

        cut.Find("[data-watch-local=iteration]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["calc", "status.Detail.Owner", "iteration"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll("[data-watch-popover]"));
        Assert.Equal("false", cut.Find("[data-watch-local=iteration]").GetAttribute("data-selected"));

        Return(store, requests);
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-watch-local=iteration]").GetAttribute("data-selected")), UnitTimeouts.Hang);

        cut.Find("[data-watch-local=calc]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["status.Detail.Owner", "iteration"], requests.ObservationConfigurationCalls[^1].Row!.Expressions), UnitTimeouts.Hang);
        Return(store, requests);

        cut.Find("[data-watch-expression='status.Detail.Owner'] [data-watch-remove]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["iteration"], requests.ObservationConfigurationCalls[^1].Row!.Expressions), UnitTimeouts.Hang);
        Return(store, requests);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-watch-expression]")), UnitTimeouts.Hang);

        cut.Find("[data-watch-local=iteration]").Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(4, requests.ObservationConfigurationCalls.Count);
            var last = requests.ObservationConfigurationCalls[^1].Row!;
            Assert.Equal((true, 0), (last.IsTracing, last.Expressions.Count));
        }, UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll("[data-watch-popover]"));
    }

    /// <summary>Choosing a variable on a statement without a value recording also places a value recording that is on (the value recording holds the expressions).</summary>
    [Fact]
    public void Watch_ShouldPlaceTheTracepoint_WhenTheStatementHasNone()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var target = WithLocals(store, "calc");
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, target);
        cut.Find("[data-operation=watch]").Click();
        Assert.Equal("false", cut.Find("[data-watch-local=calc]").GetAttribute("data-selected"));
        cut.Find("[data-watch-local=calc]").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ProjectKey, (int?)0, true), (call.ProjectStableKey, call.StatementId, call.Row!.IsTracing));
            Assert.Equal(["calc"], call.Row.Expressions);
        }, UnitTimeouts.Hang);
    }

    // The accepted row has come back as a fact (the copy of the current set).
    private static void Return(StubObservationState store, StubDebuggerRequests requests)
    {
        var row = requests.Rows[(ObservationSet.DefaultId, ProjectKey, 0)];
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(store.ObservationConfiguration.Snapshot.Revision + 1, AcceptedObservationConfiguration.FromSets([Default(row)])));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
    }
}
