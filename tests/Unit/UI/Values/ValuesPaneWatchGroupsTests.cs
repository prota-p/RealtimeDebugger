using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using Bunit;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Values.ValuesPaneWatchHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>The 2 groups at the root level of Values (`Watch` → `Locals`): headings and counts, the one line when there are no expressions, the name-only groups of a statement not hit yet, and `Add to watch` of Locals rows.</summary>
public sealed class ValuesPaneWatchGroupsTests
{
    /// <summary>If the hit has no expressions, shows one line that tells how to add under the `Watch` heading (count 0), and `Locals` is all the variables.</summary>
    [Fact]
    public void WatchGroup_ShouldSayHowToAdd_WhenTheHitHasNoExpressions()
    {
        using var context = CreateContext(out _, out _, out var focus, builder => builder
            .WithLatestHit(0, [new VariableNode("order", "Order", "{Order}", VariableKind.Object, [])], []));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order']")), UnitTimeouts.Hang);

        Assert.Equal(["0", "1"], cut.FindAll("[data-var-group-head] .var-group-count").Select(count => count.TextContent));
        Assert.Equal("No watch expressions. Add one from a Locals row.", cut.Find("[data-watch-empty]").TextContent);
    }

    /// <summary>
    /// A statement not hit yet also shows the same 2 groups after saying it is not hit yet: the expressions of the current set and the variable names of the Map, with `—` as values (cannot be opened).
    /// `Add to watch` can add from a Locals name row.
    /// </summary>
    [Fact]
    public void NotHitStatement_ShouldListWatchAndLocalNames_WithoutValues()
    {
        using var context = CreateContext(out var requests, out _, out var focus, builder => builder
            .WithStatement(fileIndex: 0, startLine: 6, endLine: 6, locals: ["calc"])
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 1))
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 1, expression: "calc.LastResult")));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(1);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='calc']")), UnitTimeouts.Hang);

        Assert.Equal("noHit", cut.Find("[data-pane-content=Values]").GetAttribute("data-values-state"));
        Assert.Equal(["watch", "locals"], cut.FindAll("[data-var-group-head]").Select(head => head.GetAttribute("data-var-group-head")));
        Assert.Equal(
            [("calc.LastResult", "watch-expression", "true", "—"), ("calc", "local", "true", "—")],
            cut.FindAll("[data-depth='0']").Select(row => (row.GetAttribute("data-var-expr"), row.GetAttribute("data-origin"), row.GetAttribute("data-before-hit"), row.QuerySelector(".var-summary")!.TextContent)));
        Assert.Empty(cut.FindAll("[data-depth='0'] [data-row-action=expand]:not([disabled])"));

        cut.Find("[data-var-expr='calc']").ContextMenu();
        surface.Find("[data-operation=addValueToWatch]").Click();

        cut.WaitForAssertion(
            () =>
            {
                var call = Assert.Single(requests.ObservationConfigurationCalls);
                Assert.Equal((int?)1, call.StatementId);
                Assert.Equal(["calc"], call.Row!.Expressions);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// Expressions added and removed after the hit are both rows of the `Watch` group (and counted in its heading), each with a note in text and the reason in the hover.
    /// The added one has `—`, cannot be opened, and is an expression of the current set (edited in place). The removed one keeps its value and its value menu.
    /// </summary>
    [Fact]
    public void WatchGroup_ShouldNoteExpressionsThatDifferFromTheCurrentSet()
    {
        using var context = CreateContext(out var requests, out var store, out var focus, builder => builder
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Count")));
        var row = Row("src/App", 0, "order.Count");
        store.ObservationConfiguration = StateOf(Default(row));
        requests.Rows[(ObservationSet.DefaultId, "src/App", 0)] = row;
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        Assert.Equal("2", cut.Find("[data-var-group-head=watch] .var-group-count").TextContent);
        Assert.Equal(
            [("order.Count", "notRecorded", "—", "not recorded in this hit", "expression"), ("order.Total", "notWatched", "9.5", "no longer watched", "value")],
            cut.FindAll("[data-origin='watch-expression']").Select(node => (
                node.GetAttribute("data-var-expr"), node.GetAttribute("data-watch-gap"), node.QuerySelector(".var-summary")!.TextContent,
                node.QuerySelector("[data-watch-gap-note]")!.TextContent, node.GetAttribute("data-op-target"))));
        var added = cut.Find("[data-var-expr='order.Count']");
        Assert.Null(added.GetAttribute("data-expanded"));
        Assert.Equal("In the current observation set, but this hit was recorded without it. It is recorded from the next hit of this statement.", added.GetAttribute("title"));
        Assert.Equal("Recorded at this hit. The current observation set does not record it now, so later hits do not have it.", cut.Find("[data-var-expr='order.Total'] [data-watch-gap-note]").GetAttribute("title"));

        cut.Find("[data-var-expr='order.Count'] .var-name").DoubleClick();
        cut.Find("[data-row-edit]").Input("order.Size");
        cut.Find("[data-row-edit]").KeyDown("Enter");
        cut.WaitForAssertion(() => Assert.Equal(["order.Size"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>An expression that is both in the hit and in the current set has neither the mark nor the note.</summary>
    [Fact]
    public void WatchRow_ShouldHaveNoNote_WhenTheHitAndTheCurrentSetAgree()
    {
        using var context = CreateContext(out _, out _, out var focus, OwnedTotal);
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        Assert.Empty(cut.FindAll("[data-watch-gap], [data-watch-gap-note]"));
    }

    /// <summary>
    /// A hit made with the setting not to record Locals: `not recorded` just once beside the count of the `Locals` heading (the reason in the hover). Rows have only names with `—` as values (the same text as a statement not hit yet),
    /// and `Add to watch` can make them expressions. Not shown in the heading of a hit that recorded them.
    /// </summary>
    [Fact]
    [Trait("Spec", "Spec.Trace.LocalsCanBeLeftOut")]
    public void LocalsGroup_ShouldSayNotRecordedOnce_AndListNamesWithoutValues_WhenTheHitSkippedLocals()
    {
        using var context = CreateContext(out var requests, out _, out var focus, builder => builder
            .WithStatement(fileIndex: 0, startLine: 6, endLine: 6, locals: ["calc", "iteration"])
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 1))
            .WithLatestHit(1, [], [new VariableNode("calc.LastResult", "System.Int32", "30", VariableKind.Primitive, [])], localsNotRecorded: true));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(1);
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='calc']")), UnitTimeouts.Hang);

        var note = cut.Find("[data-var-group-head=locals] [data-locals-not-recorded]");
        Assert.Equal("not recorded", note.TextContent);
        Assert.Contains("Record locals", note.GetAttribute("title"));
        Assert.Single(cut.FindAll("[data-locals-not-recorded]"));
        Assert.Equal(
            [("calc.LastResult", "30"), ("calc", "—"), ("iteration", "—")],
            cut.FindAll("[data-depth='0']").Select(row => (row.GetAttribute("data-var-expr"), row.QuerySelector(".var-summary")!.TextContent)));

        cut.Find("[data-var-expr='iteration']").ContextMenu();
        surface.Find("[data-operation=addValueToWatch]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["iteration"], Assert.Single(requests.ObservationConfigurationCalls).Row!.Expressions), UnitTimeouts.Hang);
    }

    /// <summary>The row of an expression with an extent written in the current set has a mark after the name (the numbers are in the hover). Not shown for expressions with the default extent or for Locals rows.</summary>
    [Fact]
    public void WatchRow_ShouldMarkAnExpressionThatRecordsMoreThanTheSummary()
    {
        using var context = CreateContext(out _, out var store, out var focus, OwnedTotal);
        var row = Row("src/App", 0) with { Trace = new TraceIntent(Enabled: true, [new WatchExpression("order.Total", Elements: 10, Depth: 1)]) };
        store.ObservationConfiguration = StateOf(Default(row));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);

        var mark = cut.Find("[data-origin='watch-expression'][data-var-expr='order.Total'] [data-extent]");
        Assert.Equal("Records more than the summary at each hit: elements 10, depth 1. Change it with Extent….", mark.GetAttribute("title"));
        Assert.Contains("layers", mark.QuerySelector("use")!.GetAttribute("href"));
        Assert.Single(cut.FindAll("[data-extent]"));
    }

    /// <summary>
    /// An expression with the default extent shows no mark. Even if only the extent is changed (and the display content is the same), the mark appears when the configuration comes back (does not wait for the next hit).
    /// </summary>
    [Fact]
    public void WatchRow_ShouldMarkTheExpression_AsSoonAsItsExtentChanges()
    {
        using var context = CreateContext(out _, out var store, out var focus, OwnedTotal);
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "order.Total")));
        var cut = context.Render<ValuesPane>();
        focus.SelectStatement(0);
        WaitForTree(cut);
        Assert.Empty(cut.FindAll("[data-extent]"));

        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0) with { Trace = new TraceIntent(Enabled: true, [new WatchExpression("order.Total", Elements: 3)]) }));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-var-expr='order.Total'] [data-extent]")), UnitTimeouts.Hang);
    }

    /// <summary>`Add to watch` of a Locals row is not shown if the variable is already among the expressions of that statement in the current set. An expression row has `Remove` (expression section).</summary>
    [Fact]
    public void LocalRow_ShouldNotOfferAddToWatch_WhenTheVariableIsAlreadyWatched()
    {
        var order = new VariableNode("order", "Order", "{Order}", VariableKind.Object, []);
        using var context = CreateContext(out _, out var store, out var focus, builder => builder
            .WithLatestHit(0, [order], [order])
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "order")));
        store.ObservationConfiguration = StateOf(Default(Row("src/App", 0, "order")));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<RealtimeDebugger.UI.Components.Operations.OperationSurfacePane>();
        focus.SelectStatement(0);
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-var-expr='order']").Count), UnitTimeouts.Hang);

        cut.Find("[data-origin='local'][data-var-expr='order']").ContextMenu();
        Assert.Equal(["copyValue", "copyValueExpression"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-origin='watch-expression'][data-var-expr='order']").ContextMenu();
        Assert.Contains("removeExpression", surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        Assert.DoesNotContain("addValueToWatch", surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
    }
}
