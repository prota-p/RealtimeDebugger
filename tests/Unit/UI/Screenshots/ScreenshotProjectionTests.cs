using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.Tests.Unit.UI.Screenshots;

/// <summary>
/// Locks in the Projection of `Screen` / `Plugin Track` (assignment of as-of states, conversion to data URIs, assignment to columns) with a history built by hand.
/// Drawing belongs to <c>ScreenshotPaneTests</c> and <c>TimelinePaneTests</c>.
/// </summary>
public sealed class ScreenshotProjectionTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddMinutes(3);

    /// <summary>The capture state (shown in LIVE while there is no screen) has no image, only that it is capturing and the title of the target window.</summary>
    [Fact]
    public void Live_WhenCapturing_ShouldCarryTheTargetTitle_ButNoImage()
    {
        var detail = ScreenshotProjection.Live([Coverage(ScreenshotCoverageState.Capturing, "Realtime Debugger")]);

        Assert.Equal(ScreenshotState.Capturing, detail.State);
        Assert.Equal("Realtime Debugger", detail.TargetTitle);
        Assert.Null(detail.ImageDataUri);
    }

    /// <summary>There is one capture per run, so the current values of project × entry are folded into the run dimension. The priority is capturing → minimized → no window → not captured.</summary>
    [Theory]
    [InlineData(ScreenshotCoverageState.Capturing, ScreenshotState.Capturing)]
    [InlineData(ScreenshotCoverageState.Minimized, ScreenshotState.Minimized)]
    [InlineData(ScreenshotCoverageState.Unbound, ScreenshotState.NotCovered)]
    public void Live_ShouldFoldToTheStrongestState(ScreenshotCoverageState strongest, ScreenshotState expected)
    {
        // However many entries are not captured, if there is even one stronger state, that is the answer for the run
        var detail = ScreenshotProjection.Live(
            [Coverage(ScreenshotCoverageState.Invalid, ""), Coverage(strongest, ""), Coverage(ScreenshotCoverageState.Invalid, "")]);

        Assert.Equal(expected, detail.State);
    }

    /// <summary>If there are only entries that are not captured, "not captured". There is an intent, so it is a state separate from "no intent".</summary>
    [Fact]
    public void Live_WithOnlyInvalidEntries_ShouldSayInvalid()
    {
        var detail = ScreenshotProjection.Live([Coverage(ScreenshotCoverageState.Invalid, "")]);

        Assert.Equal(ScreenshotState.Invalid, detail.State);
    }

    /// <summary>If the intent is on a project outside the run of the Focus, that run has no coverage at all (a path hit on the real thing).</summary>
    [Fact]
    public void Live_WithNoCoverage_ShouldSayNoIntent()
    {
        var detail = ScreenshotProjection.Live([]);

        Assert.Equal(ScreenshotState.NoIntent, detail.State);
        Assert.Null(detail.TargetTitle);
    }

    /// <summary>If the window is unresolved, the title of the `Screenshot Coverage` comes as an empty string. The display treats it the same as "none".</summary>
    [Fact]
    public void Live_WithAnUnresolvedWindow_ShouldNotCarryAnEmptyTitle()
    {
        var detail = ScreenshotProjection.Live([Coverage(ScreenshotCoverageState.Capturing, "")]);

        Assert.Null(detail.TargetTitle);
    }

    /// <summary>If there is a screen in the Recording, gives the tick, real time, and data URI of that image (the tick is not the tick of the Focus but that of the image found).</summary>
    [Fact]
    public void Detail_InRecording_ShouldCarryTheFrameAsADataUri()
    {
        var asOf = new ScreenshotAsOf(Frame(tickSeq: 42), ScreenshotAsOfStatus.Available);

        var detail = ScreenshotProjection.Detail(asOf);

        Assert.Equal(ScreenshotState.Frame, detail.State);
        Assert.Equal(42UL, detail.TickSeq);
        Assert.Equal(At, detail.At);
        Assert.Equal("data:image/jpeg;base64,AQID", detail.ImageDataUri);
    }

    /// <summary>
    /// The reason there is no screen (not covered, before the window, no history) is mapped to an empty state. `NoHistory` is "not included",
    /// which only a Recording shows (in LIVE the pane shows the capture state instead).
    /// </summary>
    [Theory]
    [InlineData(ScreenshotAsOfStatus.NotCovered, ScreenshotState.NotCovered)]
    [InlineData(ScreenshotAsOfStatus.BeforeWindow, ScreenshotState.BeforeFirst)]
    [InlineData(ScreenshotAsOfStatus.NoHistory, ScreenshotState.NotIncluded)]
    public void Detail_InRecording_ShouldMapEveryReasonToAnEmptyState(ScreenshotAsOfStatus status, ScreenshotState expected)
    {
        var detail = ScreenshotProjection.Detail(ScreenshotAsOf.None(status));

        Assert.Equal(expected, detail.State);
        Assert.Null(detail.ImageDataUri);
        Assert.Null(detail.TickSeq);
    }

    /// <summary>The track places a thumbnail in each column that has a `Screenshot Frame`. Rows outside the visible range are dropped.</summary>
    [Fact]
    public void Track_ShouldPlaceThumbnailsOnTheColumnsThatHaveAFrame()
    {
        var history = History(from: 100, to: 109, Thumbnail(99), Thumbnail(100), Thumbnail(105), Thumbnail(200));

        var track = ScreenshotProjection.Track(history, from: 100, to: 109, ticksPerColumn: 1, columnCount: 10);

        Assert.Equal(10, track.ColumnCount);
        Assert.Equal([(100UL, 0), (105UL, 5)], track.Tiles.Select(tile => (tile.TickSeq, tile.Column)));
        Assert.All(track.Tiles, tile => Assert.StartsWith("data:image/jpeg;base64,", tile.ImageDataUri, StringComparison.Ordinal));
    }

    /// <summary>At a zoom where several rows fold into one column, the as-of of the column (the last image) remains.</summary>
    [Fact]
    public void Track_ShouldKeepTheLastFrameOfEachColumn()
    {
        var history = History(from: 1, to: 6, Thumbnail(1), Thumbnail(2), Thumbnail(5));

        var track = ScreenshotProjection.Track(history, from: 1, to: 6, ticksPerColumn: 3, columnCount: 2);

        Assert.Equal([(2UL, 0), (5UL, 1)], track.Tiles.Select(tile => (tile.TickSeq, tile.Column)));
    }

    /// <summary>The result made with the currently shown content passed is the same as the one made without it (only for the same image is the previous content returned as is).</summary>
    [Fact]
    [Trait("Cache", "ScreenshotProjection.Detail")]
    public void Detail_ShouldBeTheSame_WithAndWithoutThePreviousResult()
    {
        var first = new ScreenshotAsOf(new ScreenshotFrame(10, At, 1280, 720, new byte[] { 1 }), ScreenshotAsOfStatus.Available);
        var next = new ScreenshotAsOf(new ScreenshotFrame(12, At.AddSeconds(1), 1280, 720, new byte[] { 2 }), ScreenshotAsOfStatus.Available);
        var none = ScreenshotAsOf.None(ScreenshotAsOfStatus.NotCovered);
        var shown = ScreenshotProjection.Detail(first);

        // The same image returns the previous content as is (not assembled again). For another image or an answer of none, it is the same whether or not the previous one is passed.
        Assert.Same(shown, ScreenshotProjection.Detail(first, shown));
        Assert.Equal(ScreenshotProjection.Detail(first), ScreenshotProjection.Detail(first, shown));
        Assert.Equal(ScreenshotProjection.Detail(next), ScreenshotProjection.Detail(next, shown));
        Assert.Equal(ScreenshotProjection.Detail(none), ScreenshotProjection.Detail(none, shown));
        Assert.Equal(ScreenshotProjection.Detail(first), ScreenshotProjection.Detail(first, ScreenshotProjection.Detail(none)));
    }

    /// <summary>A band made by reusing the display content of the previous visible range is the same as one made from scratch (even when the range shifts forward so that old thumbnails drop out, and the last tick is captured again).</summary>
    [Fact]
    [Trait("Cache", "ScreenshotProjection.Track")]
    public void Track_ShouldBeTheSame_WithAndWithoutThePreviousResult()
    {
        static ScreenshotThumbnail Thumb(ulong tick, byte content) => new(tick, At, 160, 90, new[] { content });
        ScreenshotHistory History(ulong from, ulong to, params ScreenshotThumbnail[] frames) => new(RunId, from, to, frames, []);

        var shown = ScreenshotProjection.Track(History(1, 100, Thumb(5, 1), Thumb(40, 2), Thumb(100, 3)), 1, 100, 1, 100);
        // The range shifted to [20, 103]. Tick 100 was captured again (content 4), and tick 102 was added.
        ScreenshotThumbnail[] later = [Thumb(100, 4), Thumb(102, 5)];

        var recycled = ScreenshotProjection.Track(History(100, 103, later), 20, 103, 1, 84, shown, carriedBefore: 100);
        var fresh = ScreenshotProjection.Track(History(20, 103, [Thumb(40, 2), .. later]), 20, 103, 1, 84);

        Assert.Equal(fresh.ColumnCount, recycled.ColumnCount);
        Assert.Equal(fresh.Tiles, recycled.Tiles);
        Assert.Equal([40UL, 100UL, 102UL], recycled.Tiles.Select(tile => tile.TickSeq));
    }

    /// <summary>An empty track if there is no history (a run that was not captured, not included in the Recording). The width of the band stays that of the visible range.</summary>
    [Fact]
    public void Track_ShouldBeEmpty_WhenThereIsNoHistory()
    {
        var track = ScreenshotProjection.Track(history: null, from: 1, to: 4, ticksPerColumn: 1, columnCount: 4);

        Assert.Equal(4, track.ColumnCount);
        Assert.Empty(track.Tiles);
    }

    private static ScreenshotCoverage Coverage(ScreenshotCoverageState state, string targetTitle) =>
        new(new ScreenshotCoverageKey(RunId, $"dev/debuggees/WinFormsApp-{state}"), state, targetTitle, 7, At);

    private static ScreenshotFrame Frame(ulong tickSeq) => new(tickSeq, At, 1280, 720, new byte[] { 1, 2, 3 });

    private static ScreenshotThumbnail Thumbnail(ulong tickSeq) => new(tickSeq, At, 160, 90, new byte[] { 4, 5, 6 });

    private static ScreenshotHistory History(ulong from, ulong to, params ScreenshotThumbnail[] frames) =>
        new(RunId, from, to, frames, []);
}
