using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Timeline;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using static RealtimeDebugger.Tests.Unit.UI.Timeline.TimelinePaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Timeline;

/// <summary>Locks in the timeline pane with a stub store (with stubs of the Layer 1 / Layer 2 windows) and the real renderer (bUnit). The folding rules belong to <c>TimelineProjectionTests</c>.</summary>
public sealed class TimelinePaneTests
{
    private const int ColumnPx = TimelineProjection.ColumnPx;

    /// <summary>An empty state if the Focus has no run (does not go to borrow the window).</summary>
    [Fact]
    public void TimelinePane_ShouldShowEmptyState_WhenThereIsNoFocusedRun()
    {
        using var context = CreateContext(out _, out _);

        var cut = context.Render<TimelinePane>();

        var pane = cut.Find("[data-pane-content=Timeline]");
        Assert.False(pane.HasAttribute("data-tick-from"));
        Assert.NotEmpty(cut.FindAll(".empty-state"));
        Assert.Empty(cut.FindAll("[data-timeline-click]"));
    }

    /// <summary>Only selecting a run (without selecting a place) shows the activity of the whole run. The lower track is empty. While there is no run, it is an empty state that says so.</summary>
    [Fact]
    public void TimelinePane_ShouldShowTheWholeRun_WhenOnlyTheRunIsFocused()
    {
        using var context = CreateContext(out var store, out var focus);
        var text = context.Services.GetRequiredService<IUiText>();
        store.ActivityTickHistorySource = (_, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(5, 0b11));
        var cut = context.Render<TimelinePane>();
        Assert.Equal(text.TimelineNoRun, cut.Find(".empty-state").TextContent.Trim());

        store.Add(Run(tickSeq: 10));
        focus.SwitchRun(RunId);

        cut.WaitForAssertion(() => Assert.Equal("none", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-hits-unit")), UnitTimeouts.Hang);
        Assert.Equal(["4"], cut.FindAll("[data-track=activity] [data-sample]").Select(bar => bar.GetAttribute("data-sample")));
        Assert.Equal("2", cut.Find("[data-track=activity]").GetAttribute("data-max"));
        Assert.Empty(cut.FindAll("[data-track=hits] [data-sample]"));
    }

    /// <summary>LIVE draws the end of the window (following), with activity, hits, ruler, marks, boundaries, and cursor. The window of an ended run cannot be read, so the click target cannot be clicked (the reason is in the hover).</summary>
    [Fact]
    public void TimelinePane_InLive_ShouldFollowTheTail()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run(tickSeq: 1_000);
        run.MarkTerminated();
        store.Add(run);
        store.RecordingList.Add(Recording(fromTickSeq: 1, toTickSeq: 900));
        store.ActivityTickHistorySource = (_, _, from, to) => Activity(from, to, retainedFrom: 600, Diff(700, 0b11), Diff(800, 0b01));
        store.TraceTickHistorySource = (_, _, from, to) => Trace(from, to, retainedFrom: 650, Record(750));
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SelectStatement(0);

        var cut = context.Render<TimelinePane>();

        // 400 columns are visible (the default when JS cannot measure) out of 1,000 in total, so the visible range while following is the last 440 columns (overscan included).
        var pane = cut.Find("[data-pane-content=Timeline]");
        Assert.Equal("561", pane.GetAttribute("data-tick-from"));
        Assert.Equal("1000", pane.GetAttribute("data-tick-to"));
        Assert.Equal("1000", pane.GetAttribute("data-cursor-tick"));
        Assert.Equal("1", pane.GetAttribute("data-scale"));
        Assert.Equal("true", pane.GetAttribute("data-following"));
        // While following, the cursor is drawn at the end of what is visible, not inside the scrolled plot (it must not move before the scroll position is written).
        Assert.Single(cut.FindAll("[data-cursor-end] .timeline-cursor"));
        Assert.Empty(cut.FindAll(".timeline-plot .timeline-cursor"));
        Assert.Equal("statement", pane.GetAttribute("data-hits-unit"));
        Assert.NotEmpty(cut.FindAll("[data-track=activity] [data-sample]"));
        Assert.NotEmpty(cut.FindAll("[data-track=hits] [data-sample]"));
        // Column numbers run from the start of the window (not positions in the visible range). Tick 700 is column 699.
        Assert.Equal(["699", "799"], cut.FindAll("[data-track=hits] [data-sample]").Select(bar => bar.GetAttribute("data-sample")));
        Assert.Equal(["activity", "trace"], cut.FindAll("[data-boundary]").Select(line => line.GetAttribute("data-boundary")));
        // The visible range does not include tick 1, so runStart does not appear (the left edge of the window is not the start of the run).
        Assert.Equal(["runEnd", "freeze", "waitStart"], cut.FindAll("[data-marker]").Select(line => line.GetAttribute("data-marker")));
        // The ruler is every 50 ticks (4 px per column, so labels are 200 px apart).
        Assert.Equal(["600", "650"], cut.FindAll("[data-ruler-tick]").Take(2).Select(label => label.GetAttribute("data-ruler-tick")));

        // Cannot be clicked because the run has ended. `Latest` at the right edge cannot be clicked while viewing the latest.
        Assert.Equal("latest", pane.GetAttribute("data-time-position"));
        Assert.Equal("false", pane.GetAttribute("data-seekable"));
        Assert.True(pane.HasAttribute("title"));
        Assert.Equal("-1", cut.Find("[data-timeline-click]").GetAttribute("tabindex"));
        Assert.True(cut.Find("[data-timeline-action=latest]").HasAttribute("disabled"));

        cut.Find("[data-timeline-click]").Click(new MouseEventArgs { OffsetX = ColumnPx + 1 });
        cut.Find("[data-timeline-click]").KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.Null(focus.TickSeq);
    }

    /// <summary>Can be drawn even with a huge tick number (a value carried by a fake debuggee or a crafted Recording). Draws the end of the window, and column numbers stay within the limit.</summary>
    [Theory]
    [Trait("Threat", "tick-range")]
    [InlineData(3_000_000_000UL)]
    [InlineData(4_294_967_296UL)]
    [InlineData(ulong.MaxValue)]
    public void TimelinePane_InLive_ShouldRender_WhenTheTickNumberIsHuge(ulong tickSeq)
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run(tickSeq));
        store.ActivityTickHistorySource = (_, _, from, to) => Activity(from, to, retainedFrom: from, new ActivityDiff(to, DateTimeOffset.UnixEpoch, [0b01]));
        store.TraceTickHistorySource = (_, _, from, to) => Trace(from, to, retainedFrom: from);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var cut = context.Render<TimelinePane>();

        var pane = cut.Find("[data-pane-content=Timeline]");
        Assert.Equal(tickSeq.ToString(System.Globalization.CultureInfo.InvariantCulture), pane.GetAttribute("data-tick-to"));
        // The bar of the last tick is in the last column of the horizontal axis (within the limit).
        var sample = Assert.Single(cut.FindAll("[data-track=activity] [data-sample]"));
        Assert.Equal("3999999", sample.GetAttribute("data-sample"));
    }

    /// <summary>In a Recording, if the cursor is outside the visible range, scrolls until it is visible, and the click position on the click target (OffsetX) becomes a seek to the first tick of that column.</summary>
    [Fact]
    public void TimelinePane_InRecording_ShouldSeekToTheClickedColumn()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 1, to: 960);
        store.OpenedRecording =opened;
        source.ActivityTickHistorySource = (_, _, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(5, 0b01));
        opened.FindRun(RunId)!.AdvanceTick(960, DateTimeOffset.UnixEpoch);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: 960);

        var cut = context.Render<TimelinePane>();

        // The cursor (tick 960 = column 959) is outside the default visible range (the first 400 columns), so it has scrolled until the cursor is visible.
        var pane = cut.Find("[data-pane-content=Timeline]");
        Assert.Equal("521", pane.GetAttribute("data-tick-from"));
        Assert.Equal("960", pane.GetAttribute("data-tick-to"));
        Assert.Null(pane.GetAttribute("data-following"));
        Assert.Equal("file", pane.GetAttribute("data-hits-unit"));

        // Clicks column 10 from the start of the visible range (1 column = 1 tick).
        cut.Find("[data-timeline-click]").Click(new MouseEventArgs { OffsetX = (10 * ColumnPx) + 1 });

        cut.WaitForAssertion(() => Assert.Equal(531UL, focus.TickSeq), UnitTimeouts.Hang);
    }

    /// <summary>In a Recording, keys can seek continuously (← → by 1 tick, with Shift by 10 ticks, Home to the start of the record, End to the latest = the end of the record).</summary>
    /// <remarks>
    /// An operation that makes up, on the time axis, for the weakness of Layer 1 that "it lights up only for a moment". The key decides the amount to move, and
    /// the Seek Policy fits it to the upper edge (it is not present here, so → stays at the value one past the end).
    /// </remarks>
    [Theory]
    [InlineData("ArrowLeft", false, 959UL)]
    [InlineData("ArrowRight", false, 961UL)]
    [InlineData("ArrowLeft", true, 950UL)]
    [InlineData("Home", false, 1UL)]
    [InlineData("End", false, null)]
    public void TimelinePane_InRecording_ShouldSeekByKey(string key, bool shift, ulong? expectedTick)
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 1, to: 960);
        store.OpenedRecording =opened;
        source.ActivityTickHistorySource = (_, _, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(5, 0b01));
        opened.FindRun(RunId)!.AdvanceTick(960, DateTimeOffset.UnixEpoch);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: 960);

        var cut = context.Render<TimelinePane>();

        // In a Recording it takes key focus (entered by a click, then finely adjusted by keys).
        Assert.Equal("0", cut.Find("[data-timeline-click]").GetAttribute("tabindex"));

        cut.Find("[data-timeline-click]").KeyDown(new KeyboardEventArgs { Key = key, ShiftKey = shift });

        cut.WaitForAssertion(() => Assert.Equal(expectedTick, focus.TickSeq), UnitTimeouts.Hang);
    }

    /// <summary>In LIVE too, keys can pin. While viewing the latest, the newest tick is the starting point, and going back stops at the start of the window (Home is also the start of the window). No Freeze happens.</summary>
    [Theory]
    [InlineData("ArrowLeft", false, 999UL)]
    [InlineData("ArrowLeft", true, 990UL)]
    [InlineData("ArrowRight", false, 1_001UL)]
    [InlineData("PageUp", false, 640UL)]
    [InlineData("Home", false, 600UL)]
    public void TimelinePane_InLive_ShouldPinByKey(string key, bool shift, ulong expectedTick)
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        GiveLiveWindow(store, focus, retainedFrom: 600);

        var cut = context.Render<TimelinePane>();
        Assert.Equal("true", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-seekable"));
        Assert.Equal("0", cut.Find("[data-timeline-click]").GetAttribute("tabindex"));

        cut.Find("[data-timeline-click]").KeyDown(new KeyboardEventArgs { Key = key, ShiftKey = shift });

        Assert.Equal((FocusMode.Live, (ulong?)expectedTick), (focus.Mode, focus.TickSeq));
        Assert.Empty(requests.FreezeCalls);
    }

    /// <summary>Clicking the LIVE band pins to that tick without a Freeze (the read source stays LIVE). `Latest` at the right edge and End return to the latest.</summary>
    [Fact]
    public void TimelinePane_InLive_ShouldPinToTheClickedColumn_WithoutFreezing_AndFollowAgain()
    {
        using var context = CreateContext(out var store, out var focus, out var requests);
        GiveLiveWindow(store, focus);

        var cut = context.Render<TimelinePane>();
        var visibleFrom = ulong.Parse(cut.Find("[data-pane-content=Timeline]").GetAttribute("data-tick-from")!);
        Assert.True(cut.Find("[data-timeline-action=latest]").HasAttribute("disabled"));

        // Column 10 from the start of the visible range (1 column = 1 tick).
        cut.Find("[data-timeline-click]").Click(new MouseEventArgs { OffsetX = (10 * ColumnPx) + 1 });

        Assert.Equal((FocusMode.Live, (string?)null, (ulong?)(visibleFrom + 10)), (focus.Mode, focus.RecordingId, focus.TickSeq));
        Assert.Empty(requests.FreezeCalls);
        Assert.Empty(store.OpenCalls);
        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Timeline]");
                Assert.Equal("pinned", pane.GetAttribute("data-time-position"));
                // Following the right edge is not told while pinned.
                Assert.Null(pane.GetAttribute("data-following"));
                // While pinned, the cursor is at its tick inside the scrolled plot.
                Assert.Single(cut.FindAll(".timeline-plot .timeline-cursor"));
                Assert.Empty(cut.FindAll("[data-cursor-end]"));
                Assert.False(cut.Find("[data-timeline-action=latest]").HasAttribute("disabled"));
                Assert.Equal("ordinary", cut.Find("[data-timeline-action=latest]").GetAttribute("data-way-back"));
            },
            UnitTimeouts.Hang);

        cut.Find("[data-timeline-action=latest]").Click();

        Assert.Null(focus.TickSeq);
        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Timeline]");
                Assert.Equal("latest", pane.GetAttribute("data-time-position"));
                Assert.Equal("true", pane.GetAttribute("data-following"));
            },
            UnitTimeouts.Hang);

        focus.SeekTo(700);
        cut.Find("[data-timeline-click]").KeyDown(new KeyboardEventArgs { Key = "End" });
        Assert.Null(focus.TickSeq);
    }

    /// <summary>Even if following was turned off by scrolling left by hand in a Recording, returning to LIVE at the latest turns following on again (otherwise it would look stopped, still showing the past).</summary>
    [Fact]
    public async Task TimelinePane_ShouldFollowAgain_WhenReturningToLiveFromRecording()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 1, to: 960);
        store.OpenedRecording = opened;
        source.ActivityTickHistorySource = (_, _, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(5, 0b01));
        opened.FindRun(RunId)!.AdvanceTick(960, DateTimeOffset.UnixEpoch);
        store.Add(Run(tickSeq: 1_000));
        store.ActivityTickHistorySource = (_, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(700, 0b11));
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: null);
        var cut = context.Render<TimelinePane>();
        Assert.Equal("true", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-following"));

        // Scrolling by a person away from the right edge turns following off.
        var viewport = cut.FindComponent<TimelineViewport>();
        await cut.InvokeAsync(() => viewport.Instance.OnViewportScrolledAsync(scrollLeft: 0, clientWidth: 400, isAtEnd: false));
        cut.WaitForAssertion(() => Assert.Equal("false", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-following")), UnitTimeouts.Hang);
        // Once a person has scrolled away, the cursor is no longer kept at the end of what is visible.
        Assert.Empty(cut.FindAll("[data-cursor-end]"));

        focus.ReturnToLive(RunId, BuildId, fileIndex: 0, methodIndex: null, statementId: null);

        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Timeline]");
                Assert.Equal("1000", pane.GetAttribute("data-tick-to"));
                Assert.Equal("true", pane.GetAttribute("data-following"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>The unit of the lower track follows the finest part of the Focus (statement → method → file → project → none).</summary>
    [Fact]
    public void TimelinePane_ShouldFollowTheFinestFocusedUnit_ForTheHitsTrack()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run(tickSeq: 100));
        store.ActivityTickHistorySource = (_, _, from, to) => Activity(from, to, retainedFrom: 0, Diff(50, 0b10));
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<TimelinePane>();

        // In the project unit, picks up the ticks in which even one statement of the project was executed.
        Assert.Equal("project", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-hits-unit"));
        Assert.NotEmpty(cut.FindAll("[data-track=hits] [data-sample]"));

        // In the file unit, picks up the hits of statement 1 under it.
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        cut.WaitForAssertion(() => Assert.Equal("file", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-hits-unit")), UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll("[data-track=hits] [data-sample]"));

        focus.SelectMethod(RunId, BuildId, fileIndex: 0, methodIndex: 0);
        cut.WaitForAssertion(() => Assert.Equal("method", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-hits-unit")), UnitTimeouts.Hang);

        // Statement 0 was never set, so when the unit becomes finer the lower track becomes empty.
        focus.SelectStatement(0);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("statement", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-hits-unit"));
                Assert.Equal("true", cut.Find("[data-track=hits]").GetAttribute("data-empty"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>In a Recording, stacks one `Plugin Track` and places a thumbnail in each column that has a `Screenshot Frame`.</summary>
    [Fact]
    public void TimelinePane_InRecording_ShouldStackTheScreenshotTrack()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 1, to: 100);
        store.OpenedRecording =opened;
        source.ScreenshotHistorySource = (_, _, from, to) => Screenshots(from, to, Thumbnail(10), Thumbnail(40));
        opened.FindRun(RunId)!.AdvanceTick(100, DateTimeOffset.UnixEpoch);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: 100);

        var cut = context.Render<TimelinePane>();

        var track = cut.Find("[data-track=screenshot]");
        Assert.False(track.HasAttribute("data-empty"));
        var tiles = cut.FindAll("[data-track=screenshot] [data-screenshot-tick]");
        Assert.Equal(["10", "40"], tiles.Select(tile => tile.GetAttribute("data-screenshot-tick")));
        // Column numbers are from the start of the visible range (tick 10 is column 9). x is column × column width.
        Assert.Equal($"left:{9 * ColumnPx}px", tiles[0].GetAttribute("style"));
        Assert.Equal(["frame", "frame"], tiles.Select(tile => tile.GetAttribute("data-screenshot-state")));
    }

    /// <summary>In LIVE too, stacks one `Plugin Track` both while viewing the latest and while pinned (regardless of the read source and the position in time).</summary>
    [Fact]
    public void TimelinePane_InLive_ShouldDrawTheScreenshotTrack_WhileLatestAndWhilePinned()
    {
        using var context = CreateContext(out var store, out var focus);
        store.ScreenshotHistorySource = (_, from, to) => Screenshots(from, to, Thumbnail(700));
        GiveLiveWindow(store, focus);

        var cut = context.Render<TimelinePane>();

        Assert.Equal(["700"], cut.FindAll("[data-track=screenshot] [data-screenshot-tick]").Select(tile => tile.GetAttribute("data-screenshot-tick")));

        focus.SeekTo(700);

        cut.WaitForAssertion(() => Assert.Equal("pinned", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-time-position")), UnitTimeouts.Hang);
        Assert.Equal(["700"], cut.FindAll("[data-track=screenshot] [data-screenshot-tick]").Select(tile => tile.GetAttribute("data-screenshot-tick")));
    }

    /// <summary>
    /// While viewing the latest in LIVE, the visible range grows forward every tick. Asks only for the added part (from the last tick of the previous range on), and
    /// reuses the shown thumbnails (the reader reads the thumbnails of the range from disk each time it is asked).
    /// </summary>
    [Fact]
    public void TimelinePane_InLive_ShouldAskOnlyForTheNewTicks_WhenTheVisibleRangeGrows()
    {
        using var context = CreateContext(out var store, out var focus);
        var asked = new List<(ulong From, ulong To)>();
        store.ScreenshotHistorySource = (_, from, to) =>
        {
            asked.Add((from, to));
            return from <= 700 ? Screenshots(from, to, Thumbnail(700)) : Screenshots(from, to, Thumbnail(1_001));
        };
        GiveLiveWindow(store, focus);
        var cut = context.Render<TimelinePane>();
        Assert.Equal((561UL, 1_000UL), asked[^1]);
        asked.Clear();

        store.FindRun(RunId)!.AdvanceTick(1_001, DateTimeOffset.UnixEpoch.AddSeconds(11));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));

        cut.WaitForAssertion(
            () => Assert.Equal(["700", "1001"], cut.FindAll("[data-track=screenshot] [data-screenshot-tick]").Select(tile => tile.GetAttribute("data-screenshot-tick"))),
            UnitTimeouts.Hang);
        Assert.Equal([(1_000UL, 1_001UL)], asked);
    }

    /// <summary>
    /// The track is rebuilt only when the visible range changes. Does not ask again when only the cursor moved
    /// (the thumbnails of the visible range as data URIs make a string of several hundred KB, so they are not rebuilt on every seek).
    /// </summary>
    [Fact]
    public void TimelinePane_InRecording_ShouldNotRebuildTheScreenshotTrack_WhenOnlyTheCursorMoves()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 1, to: 100);
        store.OpenedRecording =opened;
        source.ScreenshotHistorySource = (_, _, from, to) => Screenshots(from, to, Thumbnail(10));
        opened.FindRun(RunId)!.AdvanceTick(20, DateTimeOffset.UnixEpoch);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: 20);

        var cut = context.Render<TimelinePane>();
        Assert.Equal([(1UL, 100UL)], source.ScreenshotHistoryCalls);

        // Moves only the cursor, without changing the visible range (the whole window fits in it).
        opened.FindRun(RunId)!.AdvanceTick(60, DateTimeOffset.UnixEpoch);
        focus.SeekTo(60);

        cut.WaitForAssertion(() => Assert.Equal("60", cut.Find("[data-pane-content=Timeline]").GetAttribute("data-cursor-tick")), UnitTimeouts.Hang);
        Assert.Equal([(1UL, 100UL)], source.ScreenshotHistoryCalls);
    }

    /// <summary>The state in which the live band can be clicked (there is a running run and a window).</summary>
    private static void GiveLiveWindow(StubObservationState store, FocusState focus, ulong retainedFrom = 0)
    {
        store.Add(Run(tickSeq: 1_000));
        store.ActivityTickHistorySource = (_, _, from, to) => Activity(from, to, retainedFrom, Diff(700, 0b11));
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
    }

    /// <summary>A run with 1 project that has 1 file and 2 statements.</summary>
    private static RunState Run(ulong tickSeq)
    {
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", Map(), ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(tickSeq, DateTimeOffset.UnixEpoch.AddSeconds(10));
        return run;
    }

    private static TraceTickHistory Trace(ulong from, ulong to, ulong retainedFrom, params TraceTickRecord[] records) =>
        new(from, to, records, retainedFrom, latestObservedTickSeq: to);

    private static ScreenshotHistory Screenshots(ulong from, ulong to, params ScreenshotThumbnail[] frames) =>
        new(RunId, from, to, frames, []);

    private static ScreenshotThumbnail Thumbnail(ulong tickSeq) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), 160, 90, new byte[] { 1, 2, 3 });

    private static TraceTickRecord Record(ulong tickSeq) =>
        new(
            tickSeq,
            DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100),
            [new WaitStartEntry(BuildId, StatementId: 0, ThreadId: 1, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), LimitMs: null)],
            []);
}
