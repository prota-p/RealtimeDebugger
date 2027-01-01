using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Shared;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>
/// Locks in the range the list draws and the distinction between the list's own moves and scrolling by a person, in an environment without JS (bUnit).
/// C# holds the state (the range, the last known position), and JS only measures, notifies and returns the position, so replacing the return values of JS
/// and sending the notifications by hand is enough to check the whole judgment here.
/// </summary>
public sealed class VirtualizedListTests : IDisposable
{
    private const string ModulePath = "./_content/RealtimeDebugger.UI/Components/Shared/VirtualizedList.razor.js";

    // 10 px rows in a 100 px container: 10 rows are visible, and 10 more are drawn before and after them.
    private const int ItemSize = 10;
    private const int Height = 100;
    private const int Overscan = 10;

    private readonly BunitContext _context = new();
    private readonly List<bool> _userScrolls = [];
    private readonly BunitJSModuleInterop _module;
    private readonly JSRuntimeInvocationHandler<VirtualizedList<int>.ListMeasure?> _observe;
    private readonly JSRuntimeInvocationHandler<double?> _scrollToEnd;

    // JS does not run (bUnit). Only the return values of the list's JS are replaced.
    public VirtualizedListTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _module = _context.JSInterop.SetupModule(ModulePath);
        _module.Mode = JSRuntimeMode.Loose;
        _observe = _module.Setup<VirtualizedList<int>.ListMeasure?>("observe", _ => true);
        _observe.SetResult(new VirtualizedList<int>.ListMeasure(Top: 0, Height));
        _scrollToEnd = _module.Setup<double?>("scrollToEnd", _ => true);
        _scrollToEnd.SetResult(null);
    }

    /// <summary>Without a rendering surface to measure, every row is drawn (panes are checked in bUnit by C# state alone).</summary>
    [Fact]
    public void List_ShouldDrawEveryRow_WhenTheHeightCannotBeMeasured()
    {
        _observe.SetResult(null);

        var cut = Render(count: 300);

        Assert.Equal(Enumerable.Range(0, 300), Rows(cut));
    }

    /// <summary>Once measured, only the visible rows and the overscan are drawn, and the spacers stand in for the rest (the total height stays the count times the row height).</summary>
    [Fact]
    public void List_ShouldDrawTheVisibleRowsAndTheOverscan_WhenMeasured()
    {
        var cut = Render(count: 300);

        Assert.Equal(Enumerable.Range(0, 10 + Overscan), Rows(cut));
        Assert.Equal(["height:0px", "height:2800px"], Spacers(cut));
    }

    /// <summary>A scroll within the overscan keeps the drawn rows (no redraw per row), and a scroll beyond it draws around the new position.</summary>
    [Fact]
    public async Task Scroll_ShouldKeepTheRange_UntilTheViewNearsItsEdge()
    {
        var cut = Render(count: 300);
        var rendersBefore = cut.RenderCount;

        // Rows 4..13 are in view: 6 spare rows remain below (the range ends at row 20).
        await NotifyAsync(cut, top: 40);
        Assert.Equal(rendersBefore, cut.RenderCount);

        // Rows 100..109 are in view.
        await NotifyAsync(cut, top: 1_000);
        Assert.Equal(Enumerable.Range(90, 10 + (Overscan * 2)), Rows(cut));
        Assert.Equal(["height:900px", "height:1800px"], Spacers(cut));
    }

    /// <summary>While following, the range is at the end from the first measured render, and the scroll position is written to the end after each render.</summary>
    [Fact]
    public void FollowEnd_ShouldDrawTheEnd_AndWriteTheScrollPosition()
    {
        var cut = Render(count: 300, followEnd: true);

        Assert.Equal(299, Rows(cut)[^1]);
        Assert.NotEmpty(_module.Invocations["scrollToEnd"]);
    }

    /// <summary>
    /// While following, the render in which the count grows already draws the new last row (it does not wait for the scroll position to be written and notified back),
    /// and still draws the rows in view before that write, so the frame in between shows no blank row.
    /// </summary>
    [Fact]
    public void FollowEnd_ShouldDrawTheNewLastRow_InTheRenderThatGrowsTheCount()
    {
        // The list is at the end of 300 rows: rows 290..299 are in view.
        _observe.SetResult(new VirtualizedList<int>.ListMeasure(Top: 2_900, Height));
        var cut = Render(count: 300, followEnd: true);
        var writesBefore = _module.Invocations["scrollToEnd"].Count;
        var rendersBefore = cut.RenderCount;
        _scrollToEnd.SetResult(2_920);

        cut.Render(parameters => parameters.Add(list => list.Count, 302));

        var rows = Rows(cut);
        Assert.Equal(301, rows[^1]);
        Assert.Contains(290, rows);
        Assert.Equal(["height:2800px", "height:0px"], Spacers(cut));
        Assert.Equal(writesBefore + 1, _module.Invocations["scrollToEnd"].Count);
        // The write of the position does not draw again (one render per growth).
        Assert.Equal(rendersBefore + 1, cut.RenderCount);
    }

    /// <summary>When following starts far from the end, only the end is drawn (the rows in view and the end cannot both be drawn).</summary>
    [Fact]
    public void FollowEnd_ShouldDrawOnlyTheEnd_WhenTheViewIsFarFromIt()
    {
        var cut = Render(count: 300);

        cut.Render(parameters => parameters.Add(list => list.FollowEnd, true));

        Assert.Equal(Enumerable.Range(280, 20), Rows(cut));
    }

    /// <summary>A notification at the position the list itself moved to is not reported as scrolling by a person (following is not decided again on its own by a scroll to the end).</summary>
    [Fact]
    public async Task Notification_ShouldNotBeReported_WhenItIsAtThePositionTheListMovedTo()
    {
        _scrollToEnd.SetResult(2_900);
        var cut = Render(count: 300, followEnd: true);

        await NotifyAsync(cut, top: 2_900, isAtEnd: true);

        Assert.Empty(_userScrolls);
    }

    /// <summary>
    /// A notification at a position a person moved to reports whether it is at the end, and that position is remembered anew. Later scrolls to the end are sent with that position as the condition
    /// (even if a move issued before following was turned off arrives late, JS sees the difference in position and does not move).
    /// </summary>
    [Fact]
    public async Task Notification_ShouldBeReported_AndBecomeTheConditionOfTheNextScrollToEnd_WhenTheUserMovedTheList()
    {
        _scrollToEnd.SetResult(2_900);
        var cut = Render(count: 300, followEnd: true);

        await NotifyAsync(cut, top: 500, isAtEnd: false);
        _scrollToEnd.SetResult(null);
        cut.Render(parameters => parameters.Add(list => list.Count, 301));

        Assert.Equal([false], _userScrolls);
        Assert.Equal(500d, _module.Invocations["scrollToEnd"][^1].Arguments[1]);
    }

    /// <summary>When a move did not happen (JS returned null), the position is not remembered anew (no scroll arrives, so remembering it anew would misread the next scroll by a person as the list's own move).</summary>
    [Fact]
    public async Task ScrollToEnd_ShouldKeepTheRememberedPosition_WhenTheListDidNotMove()
    {
        _scrollToEnd.SetResult(2_900);
        var cut = Render(count: 300, followEnd: true);
        _scrollToEnd.SetResult(null);
        cut.Render(parameters => parameters.Add(list => list.Count, 301));

        await NotifyAsync(cut, top: 2_900, isAtEnd: true);

        Assert.Empty(_userScrolls);
    }

    /// <summary>A resize without a scroll (the same position, another height) is not a person's scroll, and the range follows the new height.</summary>
    [Fact]
    public async Task Notification_ShouldFitTheRangeToTheNewHeight_WithoutReportingAScroll()
    {
        var cut = Render(count: 300);

        await cut.InvokeAsync(() => cut.Instance.OnViewportChangedAsync(top: 0, height: 300, isAtEnd: false));

        Assert.Empty(_userScrolls);
        Assert.Equal(Enumerable.Range(0, 30 + Overscan), Rows(cut));
    }

    /// <summary>A jump to a row out of view draws the rows there before the scroll position is written (they are in place when the scroll arrives).</summary>
    [Fact]
    public async Task ScrollIntoView_ShouldDrawTheTargetRows_BeforeTheWrite()
    {
        var cut = Render(count: 300);
        // The write stays pending until the result is given, so the rows can be read at the moment of the write.
        var write = _module.Setup<double?>("scrollIntoView", _ => true);

        var jump = cut.InvokeAsync(() => cut.Instance.ScrollIntoViewAsync(200).AsTask());
        cut.WaitForAssertion(() => Assert.NotEmpty(_module.Invocations["scrollIntoView"]), UnitTimeouts.Hang);
        var rowsAtWrite = Rows(cut);
        write.SetResult(1_950);
        await jump;

        Assert.Contains(200, rowsAtWrite);
        Assert.Contains(200, Rows(cut));
        Assert.Equal(195, cut.Instance.TopRow);
    }

    /// <summary>An upward wheel and upward keys report "not at the end" without waiting for a scroll. Downward ones and other keys are not reported.</summary>
    [Fact]
    public void WheelUpAndUpKeys_ShouldBeReportedAsLeavingTheEnd()
    {
        var cut = Render(count: 100);
        var container = cut.Find(".virtualized-list");

        container.Wheel(new WheelEventArgs { DeltaY = 100 });
        container.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        container.Wheel(new WheelEventArgs { DeltaY = -100 });
        container.KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });
        container.KeyDown(new KeyboardEventArgs { Key = "PageUp" });
        container.KeyDown(new KeyboardEventArgs { Key = "Home" });

        Assert.Equal([false, false, false, false], _userScrolls);
    }

    public void Dispose() => _context.Dispose();

    private static Task NotifyAsync(IRenderedComponent<VirtualizedList<int>> cut, double top, bool isAtEnd = false) =>
        cut.InvokeAsync(() => cut.Instance.OnViewportChangedAsync(top, Height, isAtEnd));

    private static IReadOnlyList<int> Rows(IRenderedComponent<VirtualizedList<int>> cut) =>
        [.. cut.FindAll("[data-row]").Select(row => int.Parse(row.GetAttribute("data-row")!, System.Globalization.CultureInfo.InvariantCulture))];

    private static IReadOnlyList<string?> Spacers(IRenderedComponent<VirtualizedList<int>> cut) =>
        [.. cut.FindAll(".virtualized-list-spacer").Select(spacer => spacer.GetAttribute("style"))];

    private IRenderedComponent<VirtualizedList<int>> Render(int count, bool followEnd = false) =>
        _context.Render<VirtualizedList<int>>(parameters => parameters
            .Add(list => list.Count, count)
            .Add(list => list.ItemAt, index => index)
            .Add(list => list.ItemSize, ItemSize)
            .Add(list => list.FollowEnd, followEnd)
            .Add(list => list.ItemContent, item => $"<div data-row=\"{item}\"></div>")
            .Add(list => list.OnUserScroll, atEnd => _userScrolls.Add(atEnd)));
}
