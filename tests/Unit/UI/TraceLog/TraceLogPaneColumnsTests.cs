using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Display;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.TraceLog.TraceLogPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Columns and view options of the Trace Log pane: the column headings, the order choice in the bar, the view options popover (columns, returning the width of Place to auto), and the grip for the width of Place.</summary>
public sealed class TraceLogPaneColumnsTests
{
    /// <summary>
    /// The order is chosen at the left end of the bar (before the breadcrumbs), also while there is no run. The default is the tree, and the chosen segment is marked.
    /// The view options popover does not have the order (there is one entry point).
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldChooseTheOrderInTheBar_AndNotInTheViewOptions()
    {
        using var context = CreateContext(out var store, out var focus);
        var cut = context.Render<TraceLogPane>();
        var options = context.Render<ViewOptionsPane>();

        string?[] Selected() => [.. cut.FindAll("[data-order-toggle][data-selected=true]").Select(choice => choice.GetAttribute("data-order-toggle"))];
        Assert.Equal(
            ["tree", "time", "set", "place"],
            cut.FindAll("[data-order-toggle], [data-crumbs]").Select(part => part.GetAttribute("data-order-toggle") ?? part.GetAttribute("data-crumbs")));
        Assert.Equal(["tree"], Selected());

        store.Add(Run());
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0))]);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-row-kind=hit]")), UnitTimeouts.Hang);
        cut.Find("[data-order-toggle=time]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("time", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-order"));
                Assert.Equal(["time"], Selected());
            },
            UnitTimeouts.Hang);

        cut.Find("[data-trace-columns]").ContextMenu();
        options.WaitForAssertion(() => Assert.NotEmpty(options.FindAll("[data-view-option=columns]")), UnitTimeouts.Hang);
        Assert.Empty(options.FindAll("[data-order-toggle]"));
    }

    /// <summary>
    /// Columns: the default is Time, Place, Values, and the headings have the same columns. Right-clicking the column headings opens the view options popover; an added column appears in the rows and headings, and is remembered per order.
    /// A click in the popover takes effect at once, and it stays open. In time order, the place of the same statement as the previous row (of the previous tick too) is dimmed, not omitted.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldChooseColumnsPerOrder_AndMuteTheRepeatedPlace()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0), Hit(0), Hit(1)), Record(101, Hit(1))]);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var options = context.Render<ViewOptionsPane>();
        cut.SelectTimeOrder();

        string?[] Headers() => [.. cut.FindAll("[data-column-header]").Select(header => header.GetAttribute("data-column-header"))];
        Assert.Equal(["time", "place", "values"], Headers());
        var hits = cut.FindAll("[data-row-kind=hit]");
        Assert.Equal(["time", "place", "values"], hits[0].QuerySelectorAll("[data-column]").Select(cell => cell.GetAttribute("data-column")));
        Assert.Equal([null, "true", null, "true"], hits.Select(row => row.GetAttribute("data-same-place")));
        Assert.Equal("Worker.cs:4", hits[1].QuerySelector(".trace-location")!.TextContent);

        // Right-click on the column headings → the view options popover (the options of the Trace Log). Place and Values cannot be removed, so they are not listed.
        cut.Find("[data-trace-columns]").ContextMenu(new MouseEventArgs { ClientX = 60, ClientY = 30 });
        options.WaitForAssertion(() => Assert.Equal("traceLog", options.Find("[data-view-options]").GetAttribute("data-view-options")), UnitTimeouts.Hang);
        Assert.Contains("left: 60px", options.Find("[data-view-options]").GetAttribute("style"));
        var choices = options.FindAll("[data-view-option=columns] [data-column-choice]").Select(choice => choice.GetAttribute("data-column-choice"));
        Assert.Equal(["time", "tick", "thread", "project", "method", "statementId"], choices);
        Assert.All(cut.FindAll("[data-column-header]"), header => Assert.NotEmpty(header.GetAttribute("title")!));
        Assert.EndsWith("Click to show this column", options.Find("[data-column-choice=thread]").GetAttribute("title"));
        Assert.EndsWith("Click to hide this column", options.Find("[data-column-choice=time]").GetAttribute("title"));
        options.Find("[data-column-choice=thread]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(["time", "thread", "place", "values"], Headers());
                Assert.Equal("1", cut.Find("[data-row-kind=hit] [data-column=thread]").TextContent);
            },
            UnitTimeouts.Hang);
        options.WaitForAssertion(() => Assert.Equal("true", options.Find("[data-column-choice=thread]").GetAttribute("data-selected")), UnitTimeouts.Hang);

        // Back to the tree: the columns of the tree (still the default). Back to time order: the chosen columns.
        cut.Find("[data-order-toggle=tree]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["time", "place", "values"], Headers()), UnitTimeouts.Hang);
        cut.Find("[data-order-toggle=time]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["time", "thread", "place", "values"], Headers()), UnitTimeouts.Hang);

        // Clicking outside closes it.
        options.Find(".popover-catcher").Click();
        Assert.Empty(options.FindAll("[data-view-options]"));
    }

    /// <summary>
    /// The values in a hit row are only expressions, and there is no option for it (the view options popover has no `Values`). A hit without expressions says `no watch`.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldShowOnlyExpressions_AndNoWatchForHitsWithoutExpressions()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        var withExpression = Hit(1) with { WatchExpressions = [new VariableNode("x.Length", "System.Int32", "3", VariableKind.Primitive, [])] };
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0), withExpression)]);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var options = context.Render<ViewOptionsPane>();
        cut.SelectTimeOrder();

        string?[] ShownValues() => [.. cut.FindAll("[data-row-kind=hit]").Select(row => string.Join(",", row.QuerySelectorAll(".trace-value").Select(value => value.GetAttribute("data-name"))))];
        string?[] NoWatch() => [.. cut.FindAll("[data-row-kind=hit]").Select(row => row.QuerySelector("[data-no-watch]")?.TextContent)];
        var pane = cut.Find("[data-pane-content=TraceLog]");
        Assert.Null(pane.GetAttribute("data-values-mode"));
        Assert.Equal(["", "x.Length"], ShownValues());
        Assert.Equal(["no watch", null], NoWatch());

        cut.Find("[data-trace-columns]").ContextMenu();
        options.WaitForAssertion(() => Assert.NotEmpty(options.FindAll("[data-view-option=columns]")), UnitTimeouts.Hang);
        Assert.Empty(options.FindAll("[data-view-option=values]"));
        Assert.Empty(options.FindAll("[data-values-mode-option]"));
    }

    /// <summary>
    /// Width of Place: dragging the grip fixes it, and new trace events do not move it.
    /// `Auto-fit place width` in the view options (shown only while the width is set by hand) returns it to automatic and refits it to the content.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldFixThePlaceWidthByDrag_AndReturnToAutoFromTheViewOptions()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        store.Add(run);
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        var options = context.Render<ViewOptionsPane>();
        cut.SelectTimeOrder();

        string? Width() => cut.Find("[data-pane-content=TraceLog]").GetAttribute("style");
        var auto = Width();
        Assert.Contains("--trace-place-width: min(", auto);
        Assert.Equal("auto", cut.Find("[data-place-width]").GetAttribute("data-place-width"));
        cut.Find("[data-trace-columns]").ContextMenu();
        options.WaitForAssertion(() => Assert.NotEmpty(options.FindAll("[data-view-options]")), UnitTimeouts.Hang);
        Assert.Empty(options.FindAll("[data-view-action=autoFitPlaceWidth]"));

        // Even when a new trace event comes, the width does not move without a human operation.
        window.Add(Record(101, Hit(1)));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-row-kind=hit]").Count), UnitTimeouts.Hang);
        Assert.Equal(auto, Width());

        var grip = cut.Find("[data-place-width] .splitter");
        grip.PointerDown(new PointerEventArgs { ClientX = 100 });
        cut.Find(".splitter-overlay").PointerMove(new PointerEventArgs { ClientX = 140 });
        cut.Find(".splitter-overlay").PointerUp(new PointerEventArgs { ClientX = 140 });
        Assert.Equal("fixed", cut.Find("[data-place-width]").GetAttribute("data-place-width"));
        Assert.Contains("+ 40px", Width());

        options.WaitForAssertion(() => Assert.NotEmpty(options.FindAll("[data-view-action=autoFitPlaceWidth]")), UnitTimeouts.Hang);
        Assert.NotEmpty(options.Find("[data-view-action=autoFitPlaceWidth]").GetAttribute("title")!);
        options.Find("[data-view-action=autoFitPlaceWidth]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("auto", cut.Find("[data-place-width]").GetAttribute("data-place-width"));
                Assert.Equal(auto, Width());
            },
            UnitTimeouts.Hang);
        options.WaitForAssertion(() => Assert.Empty(options.FindAll("[data-view-action=autoFitPlaceWidth]")), UnitTimeouts.Hang);
    }
}
