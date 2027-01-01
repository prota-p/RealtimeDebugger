using Bunit;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Timeline;

namespace RealtimeDebugger.Tests.Unit.UI.Timeline;

/// <summary>
/// Locks in the visible range state of the timeline container in an environment without JS (bUnit).
/// If the practice "C# holds the state, and JS only notifies input and writes output" is kept, the range moves even if JS never runs.
/// </summary>
public sealed class TimelineViewportTests : IDisposable
{
    private readonly BunitContext _context = new();

    private const int TotalColumns = 1_000;
    private const int ColumnPx = 4;
    private const int Overscan = 10;
    private const int DefaultColumns = 100;

    /// <summary>When the width cannot be measured, takes the default number of columns as the visible range, and reports the range with the overscan before and after it to the parent.</summary>
    [Fact]
    public void TimelineViewport_ShouldReportTheDefaultRange_WhenJsCannotMeasureTheWidth()
    {
        var reported = new List<TimelineViewportRange>();

        var cut = Render(reported);

        Assert.Equal(0, cut.Instance.FirstColumn);
        Assert.Equal(DefaultColumns, cut.Instance.VisibleColumns);
        // At the start there is no overscan on the left (there is nothing before 0).
        Assert.Equal(new TimelineViewportRange(0, DefaultColumns + Overscan), cut.Instance.Range);
        Assert.Equal([cut.Instance.Range], reported);
    }

    /// <summary>When given a column out of view, moves until that column is in the middle of the visible range.</summary>
    [Fact]
    public async Task ScrollToColumnAsync_ShouldMoveTheVisibleRange_WhenTheColumnIsOutOfView()
    {
        var reported = new List<TimelineViewportRange>();
        var cut = Render(reported);

        await cut.InvokeAsync(() => cut.Instance.ScrollToColumnAsync(500).AsTask());

        Assert.Equal(450, cut.Instance.FirstColumn);
        Assert.Equal(new TimelineViewportRange(440, DefaultColumns + (Overscan * 2)), cut.Instance.Range);
        Assert.Equal(cut.Instance.Range, reported[^1]);
    }

    /// <summary>Does not move when given a visible column (so that the clicked place does not jump).</summary>
    [Fact]
    public async Task ScrollToColumnAsync_ShouldNotMove_WhenTheColumnIsVisible()
    {
        var reported = new List<TimelineViewportRange>();
        var cut = Render(reported);

        await cut.InvokeAsync(() => cut.Instance.ScrollToColumnAsync(DefaultColumns - 1).AsTask());

        Assert.Equal(0, cut.Instance.FirstColumn);
        Assert.Single(reported);
    }

    /// <summary>While following, the visible range is at the end of the total columns from the first render (following in LIVE holds as C# state even without JS).</summary>
    [Fact]
    public void FollowEnd_ShouldPinTheVisibleRangeToTheTail()
    {
        var reported = new List<TimelineViewportRange>();

        var cut = Render(reported, followEnd: true);

        Assert.Equal(TotalColumns - DefaultColumns, cut.Instance.FirstColumn);
        // At the end there is no overscan on the right.
        Assert.Equal(new TimelineViewportRange(TotalColumns - DefaultColumns - Overscan, DefaultColumns + Overscan), cut.Instance.Range);
        Assert.Equal([cut.Instance.Range], reported);
    }

    /// <summary>
    /// While following, the render in which the total grows already has the range at the new end (it does not wait for the scroll position to be written and notified back),
    /// and a late notification of the position written for the previous total does not pull the range back.
    /// </summary>
    [Fact]
    public async Task FollowEnd_ShouldMoveTheRangeToTheNewTail_InTheRenderThatGrowsTheTotal()
    {
        var reported = new List<TimelineViewportRange>();
        var cut = Render(reported, followEnd: true);

        cut.Render(parameters => parameters.Add(viewport => viewport.TotalColumns, TotalColumns + 1));

        Assert.Equal(TotalColumns + 1 - DefaultColumns, cut.Instance.FirstColumn);
        Assert.Equal(new TimelineViewportRange(TotalColumns + 1 - DefaultColumns - Overscan, DefaultColumns + Overscan), cut.Instance.Range);

        await cut.InvokeAsync(() => cut.Instance.OnViewportScrolledAsync(
            scrollLeft: (TotalColumns - DefaultColumns) * ColumnPx, clientWidth: DefaultColumns * ColumnPx, isAtEnd: false));

        Assert.Equal(TotalColumns + 1 - DefaultColumns, cut.Instance.FirstColumn);
    }

    /// <summary>The scroll position is written to the end after every render while following (the DOM is not at the end right after the content grows), and never while not following.</summary>
    [Fact]
    public void FollowEnd_ShouldWriteTheScrollPosition_OnlyWhileFollowing()
    {
        var module = _context.JSInterop.SetupModule(ModulePath);
        module.Mode = JSRuntimeMode.Loose;
        var cut = Render([], followEnd: false);

        cut.Render(parameters => parameters.Add(viewport => viewport.TotalColumns, TotalColumns + 1));
        Assert.Empty(module.Invocations["scrollToEnd"]);

        cut.Render(parameters => parameters.Add(viewport => viewport.FollowEnd, true));
        cut.WaitForAssertion(() => Assert.NotEmpty(module.Invocations["scrollToEnd"]), UnitTimeouts.Hang);
    }

    /// <summary>The content for the end of what is visible is put in the track after the scrolled content (the style sheet keeps it at the end).</summary>
    [Fact]
    public void EndContent_ShouldBeRenderedInTheTrack_AfterTheScrolledContent()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        var cut = _context.Render<TimelineViewport>(parameters => parameters
            .Add(viewport => viewport.TotalColumns, TotalColumns)
            .Add(viewport => viewport.ColumnPx, ColumnPx)
            .Add(viewport => viewport.ChildContent, "<i data-scrolled></i>")
            .Add(viewport => viewport.EndContent, "<i data-end></i>"));

        var track = cut.Find(".timeline-viewport-track");
        Assert.Equal(2, track.Children.Length);
        Assert.NotNull(track.Children[0].QuerySelector("[data-scrolled]"));
        Assert.NotNull(track.Children[1].QuerySelector("[data-end]"));
    }

    /// <summary>
    /// Updates the visible range by notifications from JS (scroll position and container width), and reports a manual scroll only when a person moved it.
    /// A manual scroll is reported before the range (so that the parent that received the range does not redraw and scroll back to the right edge before turning following off).
    /// </summary>
    [Fact]
    public async Task OnViewportScrolledAsync_ShouldUpdateTheRange_AndReportUserScrolls()
    {
        var reported = new List<TimelineViewportRange>();
        var userScrolls = new List<bool>();
        var rangesSeenAtUserScroll = -1;
        var module = _context.JSInterop.SetupModule(ModulePath);
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<double?>("scrollTo", _ => true).SetResult(200);
        var cut = Render(reported, onUserScroll: isAtEnd =>
        {
            userScrolls.Add(isAtEnd);
            rangesSeenAtUserScroll = reported.Count;
        });
        var rangesBefore = reported.Count;

        await cut.InvokeAsync(() => cut.Instance.OnViewportScrolledAsync(scrollLeft: 800, clientWidth: 400, isAtEnd: false));

        Assert.Equal(200, cut.Instance.FirstColumn);
        Assert.Equal(100, cut.Instance.VisibleColumns);
        Assert.Equal(new TimelineViewportRange(190, 100 + (Overscan * 2)), cut.Instance.Range);
        // Whether the position is at the right end comes with the notification (the parent switches following without asking again).
        Assert.Equal([false], userScrolls);
        Assert.Equal(rangesBefore, rangesSeenAtUserScroll);
        Assert.Equal(rangesBefore + 1, reported.Count);

        // A notification at the position this part moved to is not a manual scroll (so that following is not turned off on its own):
        // this side remembers the position JS returned for the write, and compares the notification with it.
        await cut.InvokeAsync(() => cut.Instance.ScrollToColumnAsync(100).AsTask());
        await cut.InvokeAsync(() => cut.Instance.OnViewportScrolledAsync(scrollLeft: 200, clientWidth: 400, isAtEnd: false));

        Assert.Equal(50, cut.Instance.FirstColumn);
        Assert.Single(userScrolls);

        // A resize (the same position, another width) is not a manual scroll either.
        await cut.InvokeAsync(() => cut.Instance.OnViewportScrolledAsync(scrollLeft: 200, clientWidth: 800, isAtEnd: false));

        Assert.Equal(200, cut.Instance.VisibleColumns);
        Assert.Single(userScrolls);
    }

    /// <summary>
    /// The scroll to the end is sent with the position this side last knew as its condition (JS moves only while the container is still there),
    /// so a write issued before a person moved the container does not take the position away when it arrives late.
    /// </summary>
    [Fact]
    public async Task ScrollToEnd_ShouldCarryTheLastKnownPosition_AsItsCondition()
    {
        var module = _context.JSInterop.SetupModule(ModulePath);
        module.Mode = JSRuntimeMode.Loose;
        var cut = Render([], followEnd: true);

        await cut.InvokeAsync(() => cut.Instance.OnViewportScrolledAsync(scrollLeft: 120, clientWidth: 400, isAtEnd: false));
        cut.Render(parameters => parameters.Add(viewport => viewport.TotalColumns, TotalColumns + 1));

        Assert.Equal(120d, module.Invocations["scrollToEnd"][^1].Arguments[1]);
    }

    public void Dispose() => _context.Dispose();

    private const string ModulePath = "./_content/RealtimeDebugger.UI/Components/Timeline/TimelineViewport.razor.js";

    private IRenderedComponent<TimelineViewport> Render(List<TimelineViewportRange> reported, bool followEnd = false, Action<bool>? onUserScroll = null)
    {
        // JS does not run (bUnit). Module imports and calls are let through, and the visible range moves by C# state alone.
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        return _context.Render<TimelineViewport>(parameters => parameters
            .Add(viewport => viewport.TotalColumns, TotalColumns)
            .Add(viewport => viewport.ColumnPx, ColumnPx)
            .Add(viewport => viewport.Overscan, Overscan)
            .Add(viewport => viewport.DefaultColumns, DefaultColumns)
            .Add(viewport => viewport.FollowEnd, followEnd)
            .Add(viewport => viewport.OnViewportChanged, reported.Add)
            .Add(viewport => viewport.OnUserScroll, isAtEnd => onUserScroll?.Invoke(isAtEnd)));
    }
}
