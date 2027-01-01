using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>
/// Locks in the children of a sequence read later (elements → status row → `Raw view`), the count field and `Read`, and elements pointed to by order, with a stub of the command entry.
/// The root sequence is read by a free expression (the response keeps the <see cref="SequenceState"/> shape of the protocol).
/// </summary>
public sealed class ValuesPaneSequenceTests
{
    private const string ListType = "System.Collections.Generic.List`1[[System.Int32, System.Private.CoreLib, Version=10.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e]]";

    /// <summary>
    /// A sequence with more: elements → status row (copied count, total count) → `Raw view`. The initial number in the count field is twice the present one, since the count exceeds 1,000.
    /// The type name is shown short, with the full name in the hover. Typing a number and clicking `Read` writes it to `elements` and rereads, and the children are replaced.
    /// </summary>
    [Fact]
    public void TakenWithMore_ShouldListElementsThenStatusRowThenRawView_AndReadWithTheTypedCount()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 2340, More: true), Elements(call.Extent?.Elements ?? 3))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "items");

        cut.WaitForAssertion(() => Assert.Equal(["items[0]", "items[1]", "items[2]", "sequence-status", "raw-view"], DepthOneRows(cut)), UnitTimeouts.Hang);
        var root = cut.Find("[data-var-expr='items']");
        Assert.Equal("List<Int32>", root.QuerySelector(".var-type")!.TextContent);
        Assert.StartsWith(ListType, root.QuerySelector(".var-type")!.GetAttribute("title"));
        var status = cut.Find("[data-var-group=sequence-status]");
        Assert.Equal(("taken", "3", "2340", "true"), (status.GetAttribute("data-sequence-status"), status.GetAttribute("data-sequence-shown"), status.GetAttribute("data-sequence-count"), status.GetAttribute("data-sequence-more")));
        Assert.Equal("6", cut.Find("[data-sequence-count-input]").GetAttribute("value"));
        // The status row and `Raw view` are not values (no expression, and no `⋯`).
        Assert.Null(status.GetAttribute("data-var-expr"));
        Assert.Null(cut.Find("[data-var-group=raw-view]").GetAttribute("data-var-expr"));
        Assert.Empty(cut.FindAll("[data-var-group=sequence-status] [data-row-action=more], [data-var-group=raw-view] [data-row-action=more]"));
        Assert.Equal([null], commands.Calls.Select(call => call.Extent));

        cut.Find("[data-sequence-count-input]").Input("300");
        cut.Find("[data-row-action=read-elements]").Click();

        cut.WaitForAssertion(() => Assert.Equal("300", cut.Find("[data-var-group=sequence-status]").GetAttribute("data-sequence-shown")), UnitTimeouts.Hang);
        Assert.Equal(300, commands.Calls[^1].Extent!.Elements);
        Assert.Equal("items", commands.Calls[^1].Expression);
        Assert.Equal("600", cut.Find("[data-sequence-count-input]").GetAttribute("value"));
    }

    /// <summary>
    /// A sequence copied to the end shows no status row (only `Raw view`). If the count is 1,000 or less and there are more, the initial number in the field is that count (all).
    /// With a number out of range or text that is not a number, `Read` cannot be clicked, and Enter does not send either.
    /// </summary>
    [Fact]
    public void CountedSequences_ShouldOfferAllElements_AndRefuseOutOfRangeCounts()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(call.Expression == "small"
            ? Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 2, More: false), Elements(2)))
            : Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 500, More: true), Elements(100))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "small");
        Inspect(cut, "medium");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-var-group=sequence-status]")), UnitTimeouts.Hang);
        Assert.Equal(2, cut.FindAll("[data-var-group=raw-view]").Count);
        Assert.Equal("500", cut.Find("[data-sequence-count-input]").GetAttribute("value"));
        var calls = commands.Calls.Count;
        foreach (var draft in new[] { "0", "1001", "ten" })
        {
            cut.Find("[data-sequence-count-input]").Input(draft);
            Assert.True(cut.Find("[data-row-action=read-elements]").HasAttribute("disabled"));
            cut.Find("[data-sequence-count-input]").KeyDown("Enter");
        }

        Assert.Equal(calls, commands.Calls.Count);
        cut.Find("[data-sequence-count-input]").Input("1,000");
        cut.Find("[data-sequence-count-input]").KeyDown("Enter");
        cut.WaitForAssertion(() => Assert.Equal(1000, commands.Calls[^1].Extent!.Elements), UnitTimeouts.Hang);
    }

    /// <summary>
    /// A sequence without a count (root) is not enumerated: the status row says `Not enumerated`, the count field is 100, and the hover tells that enumeration runs code.
    /// `Raw view` shows the members contained in the response as is (does not reread), and the expressions of the children inside skip the group and connect to the sequence expression. `Read` enumerates.
    /// </summary>
    [Fact]
    public void NotEnumeratedRoot_ShouldOfferEnumeration_AndShowTheMembersItHas()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(call.Extent is null
            ? Answer(call, new VariableNode(call.Expression, "Shop.Numbers+<Odd>d__0", "Shop.Numbers+<Odd>d__0", VariableKind.Object,
                [new VariableNode("Limit", "System.Int32", "9", VariableKind.Primitive, []), new VariableNode("<>2__current", "System.Int32", "0", VariableKind.Primitive, [], IsNonPublic: true)],
                Sequence: new SequenceState(SequenceStatus.NotTaken, null, More: false)))
            : Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, null, More: true), Elements(call.Extent.Elements!.Value))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "odd");

        cut.WaitForAssertion(() => Assert.Equal(["sequence-status", "raw-view"], DepthOneRows(cut)), UnitTimeouts.Hang);
        var status = cut.Find("[data-var-group=sequence-status]");
        Assert.Equal("notTaken", status.GetAttribute("data-sequence-status"));
        Assert.Contains("runs the sequence's code", status.GetAttribute("title"));
        Assert.Equal("100", cut.Find("[data-sequence-count-input]").GetAttribute("value"));

        cut.Find("[data-var-group=raw-view] [data-row-action=expand]").Click();
        Assert.NotEmpty(cut.FindAll("[data-var-expr='odd.Limit']"));
        Assert.Single(commands.Calls);
        cut.Find("[data-var-group=raw-view]").Click();
        Assert.Equal("odd", cut.Find("[data-inspect-expression]").GetAttribute("data-inspect-expression"));

        cut.Find("[data-row-action=read-elements]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(100, commands.Calls[^1].Extent!.Elements);
                Assert.Equal("100", cut.Find("[data-var-group=sequence-status]").GetAttribute("data-sequence-shown"));
                Assert.NotEmpty(cut.FindAll("[data-var-expr='odd[99]']"));
            },
            UnitTimeouts.Hang);
        Assert.Equal("200", cut.Find("[data-sequence-count-input]").GetAttribute("value"));
    }

    /// <summary>A sequence whose enumeration threw midway shows the reason after the copied elements, in the same form as the failure row of Inspect (the count field is not shown).</summary>
    [Fact]
    public void ThrownEnumeration_ShouldShowTheElementsThenTheFailure()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Threw, null, More: false, "InvalidOperationException at element 2"), Elements(2))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "broken");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-sequence-status=threw]")), UnitTimeouts.Hang);
        var failure = cut.Find("[data-sequence-status=threw]");
        Assert.Equal("failed", failure.GetAttribute("data-inspect-status"));
        Assert.Contains("InvalidOperationException at element 2", failure.TextContent);
        Assert.Equal(["broken[0]", "broken[1]", "sequence-status", "raw-view"], DepthOneRows(cut));
        Assert.Empty(cut.FindAll("[data-sequence-count-input]"));
    }

    /// <summary>Opening the `Raw view` of a sequence with a count reads just once with `elements` 0, and shows the members of the sequence and the non-public group. Closing and opening it does not reread.</summary>
    [Fact]
    public void RawView_ShouldReadTheMembersWithNoElements()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(call.Extent?.Elements == 0
            ? Answer(call, new VariableNode(call.Expression, ListType, "Count = 2", VariableKind.Object,
                [new VariableNode("Count", "System.Int32", "2", VariableKind.Primitive, []), new VariableNode("_items", "System.Int32[]", "System.Int32[]", VariableKind.Object, [], IsNonPublic: true)],
                Sequence: new SequenceState(SequenceStatus.NotTaken, 2, More: false)))
            : Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 2, More: false), Elements(2))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "items");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-group=raw-view]")), UnitTimeouts.Hang);
        cut.Find("[data-var-group=raw-view] [data-row-action=expand]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='items.Count']")), UnitTimeouts.Hang);
        Assert.Equal("live", cut.Find("[data-var-expr='items.Count']").GetAttribute("data-source"));
        Assert.Single(cut.FindAll("[data-var-group=non-public]"));
        Assert.Equal(0, commands.Calls[^1].Extent!.Elements);
        Assert.Equal("items", commands.Calls[^1].Expression);

        cut.Find("[data-var-group=raw-view] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=raw-view] [data-row-action=expand]").Click();
        Assert.Equal(2, commands.Calls.Count);
        Assert.NotEmpty(cut.FindAll("[data-var-expr='items.Count']"));
    }

    /// <summary>
    /// An element of a sequence without an index has an expression that points by order (`set.ElementAt(0)`). It can be selected like other value rows, has `⋯`, and what is under it can also be read by expression.
    /// </summary>
    [Fact]
    public void ElementsWithoutIndex_ShouldBeOrdinaryValueRows_WithAnElementAtExpression()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        var element = new VariableNode("ElementAt(0)", "Shop.Item", "Item #1", VariableKind.Object,
            [new VariableNode("Name", "System.String", "pen", VariableKind.String, []), new VariableNode("Tag", "Shop.Tag", "Shop.Tag", VariableKind.Object, [])]);
        commands.Handler = call => Task.FromResult(Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 1, More: false), element)));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "set");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='set.ElementAt(0)']")), UnitTimeouts.Hang);
        var row = cut.Find("[data-var-expr='set.ElementAt(0)']");
        Assert.Equal("ElementAt(0)", row.QuerySelector(".var-name")!.TextContent.Trim());
        Assert.NotEmpty(row.QuerySelectorAll("[data-row-action=more]"));
        Assert.NotNull(row.GetAttribute("data-op-target"));

        cut.Find("[data-var-expr='set.ElementAt(0)'] [data-row-action=expand]").Click();
        Assert.NotEmpty(cut.FindAll("[data-var-expr='set.ElementAt(0).Name']"));
        Assert.False(cut.Find("[data-var-expr='set.ElementAt(0).Tag'] [data-row-action=expand]").HasAttribute("disabled"));
    }

    /// <summary>After a read that requested the limit of one read (1,000 elements), does not show the count field and `Read`, and the hover tells about the index expression.</summary>
    [Fact]
    public void AtTheMaximum_ShouldHideTheCountInput()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 5000, More: true), Elements(Math.Min(call.Extent?.Elements ?? 100, 999)))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "big");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-sequence-count-input]")), UnitTimeouts.Hang);
        cut.Find("[data-sequence-count-input]").Input("1000");
        cut.Find("[data-row-action=read-elements]").Click();

        cut.WaitForAssertion(() => Assert.Equal("999", cut.Find("[data-var-group=sequence-status]").GetAttribute("data-sequence-shown")), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-sequence-count-input]"));
        Assert.Empty(cut.FindAll("[data-row-action=read-elements]"));
        Assert.Contains("index expression", cut.Find("[data-var-group=sequence-status]").GetAttribute("title"));
    }

    /// <summary>
    /// A sequence under the boundary row: `Read` rereads with that number while the boundary row stays open. `Read again` rereads with the same extent.
    /// Closing the boundary row discards the extent, and reopening reads with the default extent.
    /// </summary>
    [Fact]
    public void SequenceUnderTheLiveBoundary_ShouldKeepItsExtentUntilTheBoundaryCloses()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 2340, More: true), Elements(call.Extent?.Elements ?? 3))));
        var cut = context.Render<ValuesPane>();

        cut.Find("[data-var-expr='order'] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order[2]']")), UnitTimeouts.Hang);
        Assert.Equal("2", cut.Find("[data-var-expr='order[2]']").GetAttribute("data-depth"));

        cut.Find("[data-sequence-count-input]").Input("50");
        cut.Find("[data-row-action=read-elements]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order[49]']")), UnitTimeouts.Hang);
        Assert.Equal("true", cut.Find("[data-var-group=live-boundary]").GetAttribute("data-expanded"));

        cut.Find("[data-row-action=reread]").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, commands.Calls.Count), UnitTimeouts.Hang);

        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.Find("[data-var-group=live-boundary] [data-row-action=expand]").Click();
        cut.WaitForAssertion(() => Assert.Equal(4, commands.Calls.Count), UnitTimeouts.Hang);
        Assert.Equal<int?[]>([null, 50, 50, null], [.. commands.Calls.Select(call => call.Extent?.Elements)]);
        Assert.True(commands.Calls.All(call => call.Expression == "order"));
    }

    /// <summary>A sequence at an intermediate level that is not enumerated yet (a child in the response of its parent) reads by its own expression (with the default extent) when opened, and takes the form of a sequence.</summary>
    [Fact]
    public void IntermediateSequence_ShouldReadItselfWhenOpened()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(call.Expression == "cart"
            ? Answer(call, new VariableNode("cart", "Shop.Cart", "Shop.Cart", VariableKind.Object,
                [new VariableNode("History", ListType, "Count = 2", VariableKind.Object, [], Sequence: new SequenceState(SequenceStatus.NotTaken, 2, More: false))]))
            : Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 2, More: false), Elements(2))));
        var cut = context.Render<ValuesPane>();

        Inspect(cut, "cart");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='cart.History']")), UnitTimeouts.Hang);
        cut.Find("[data-var-expr='cart.History'] [data-row-action=expand]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='cart.History[1]']")), UnitTimeouts.Hang);
        Assert.Equal(("cart.History", null), (commands.Calls[^1].Expression, commands.Calls[^1].Extent));
        Assert.NotEmpty(cut.FindAll("[data-var-group=raw-view]"));
    }

    /// <summary>
    /// `Inspect last 10 elements` in the menu of a sequence row: puts `expression.TakeLast(10)` in the Inspect field and reads it (the result is a free expression row; the expression stays in the field).
    /// `Inspect count` is not shown for a sequence whose count is known. A value row that is not a sequence shows neither.
    /// </summary>
    [Fact]
    public void SequenceRowMenu_ShouldInspectTheLastElements_ByComposingAnExpression()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(Answer(call, Sequence(call.Expression, new SequenceState(SequenceStatus.Taken, 2340, More: true), Elements(3))));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<OperationSurfacePane>();
        Inspect(cut, "items");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='items[0]']")), UnitTimeouts.Hang);

        cut.Find("[data-var-expr='items[0]'] > [data-row-action=more]").Click();
        Assert.Empty(surface.FindAll("[data-operation=inspectLastElements], [data-operation=inspectCount]"));
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-var-expr='items'] > [data-row-action=more]").Click();
        Assert.Equal("Inspect last 10 elements", surface.Find("[data-operation=inspectLastElements]").TextContent.Trim());
        Assert.Empty(surface.FindAll("[data-operation=inspectCount]"));
        surface.Find("[data-operation=inspectLastElements]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='items.TakeLast(10)']")), UnitTimeouts.Hang);
        Assert.Equal(("items.TakeLast(10)", 10), (commands.Calls[^1].Expression, commands.Calls[^1].Extent?.Elements));
        Assert.Equal("items.TakeLast(10)", cut.Find("[data-inspect-input]").GetAttribute("value"));
        Assert.Empty(surface.FindAll("[data-operation]"));
    }

    /// <summary>The row of a sequence whose count is unknown (an iterator) also shows `Inspect count`, which reads `expression.Count()`.</summary>
    [Fact]
    public void SequenceRowMenu_ShouldOfferCount_OnlyWhenTheCountIsUnknown()
    {
        using var context = CreateContext(out var store, out var focus, out var commands);
        RecordedRun(store, focus);
        commands.Handler = call => Task.FromResult(call.Expression == "odd"
            ? Answer(call, new VariableNode(call.Expression, "Shop.Numbers+<Odd>d__0", "Shop.Numbers+<Odd>d__0", VariableKind.Object, [], Sequence: new SequenceState(SequenceStatus.NotTaken, null, More: false)))
            : Answer(call, new VariableNode(call.Expression, "System.Int32", "5", VariableKind.Primitive, [])));
        var cut = context.Render<ValuesPane>();
        var surface = context.Render<OperationSurfacePane>();
        Inspect(cut, "odd");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='odd']")), UnitTimeouts.Hang);

        cut.Find("[data-var-expr='odd'] > [data-row-action=more]").Click();
        Assert.Equal(
            ["inspectLastElements", "inspectCount"],
            surface.FindAll("[data-operation^=inspect]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=inspectCount]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='odd.Count()']")), UnitTimeouts.Hang);
        Assert.Equal(("odd.Count()", null), (commands.Calls[^1].Expression, commands.Calls[^1].Extent));
        Assert.Equal("odd.Count()", cut.Find("[data-inspect-input]").GetAttribute("value"));
    }

    // Lists the rows at depth 1: values by expression, and rows that are not values by group name.
    private static IEnumerable<string?> DepthOneRows(IRenderedComponent<ValuesPane> cut) =>
        cut.FindAll("[data-depth='1'], [data-sequence-status=threw]").Select(row => row.GetAttribute("data-var-group") ?? row.GetAttribute("data-var-expr"));

    private static void Inspect(IRenderedComponent<ValuesPane> cut, string expression)
    {
        cut.Find("[data-inspect-input]").Input(expression);
        cut.Find("[data-inspect-form]").Submit();
    }

    private static InspectResponse Answer(StubDebuggerRequests.Call call, VariableNode result) =>
        new("r", call.RunId, call.BuildId, ProjectStableKey: null, call.StatementId, call.Expression, InspectResponseStatus.Success, null, string.Empty, result);

    private static VariableNode Sequence(string name, SequenceState state, params VariableNode[] elements) =>
        new(name, ListType, $"Count = {state.Count}", VariableKind.Object, elements, Sequence: state);

    private static VariableNode[] Elements(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new VariableNode($"[{i}]", "System.Int32", i.ToString(System.Globalization.CultureInfo.InvariantCulture), VariableKind.Primitive, []))];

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

    /// <summary>Statement 0 has a recorded value (`order` = an Object without children). The Focus is on statement 0, and the run is alive.</summary>
    private static void RecordedRun(StubObservationState store, FocusState focus)
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithBinding(ObservationConfigurationKind.Tracepoint, UiProjectStateBuilder.Bound(statementId: 0))
            .WithLatestValue(0, new VariableNode("order", "Order", "{Order}", VariableKind.Object, []))
            .Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        focus.SelectStatement(0);
    }
}
