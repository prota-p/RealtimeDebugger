using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Screenshots;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Screenshots;

/// <summary>
/// Locks in `Screen` (<see cref="ScreenshotPane"/>) with a stub store and the real renderer (bUnit).
/// The assignment of states and the assembly of data URIs belong to <c>ScreenshotProjectionTests</c>.
/// </summary>
/// <remarks>
/// Draws with a Recording that has no snapshot (run × project) at all. `Screenshot` is a fact in the run dimension, so
/// this directly locks in that it does not depend on whether the Map of a project could be read.
/// </remarks>
public sealed class ScreenshotPaneTests
{
    private const string RecordingId = "2026-09-11_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddMinutes(5);

    /// <summary>While viewing the latest in LIVE too, draws the as-of image of the latest tick (shows the screen regardless of the read source and the position in time).</summary>
    [Fact]
    public void ScreenshotPane_InLive_WhileLatest_ShouldDrawTheFrameAsOfTheLatestTick()
    {
        using var context = CreateContext(out var store, out var focus);
        var asked = new List<ulong>();
        store.ScreenshotAtSource = (_, tickSeq) =>
        {
            asked.Add(tickSeq);
            return new ScreenshotAsOf(Frame(tickSeq - 3, 1), ScreenshotAsOfStatus.Available);
        };
        var run = Run();
        run.AdvanceTick(100, At);
        run.ApplyScreenshotCoverage(CoverageKey, Capturing("Realtime Debugger"));
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<ScreenshotPane>();

        var pane = cut.Find("[data-pane-content=Screen]");
        Assert.Equal("frame", pane.GetAttribute("data-screenshot-state"));
        Assert.Equal("97", pane.GetAttribute("data-screenshot-tick"));
        Assert.Equal(ScreenshotProjection.DataUri(new byte[] { 1 }), cut.Find("img").GetAttribute("src"));
        Assert.Equal([100UL], asked);
    }

    /// <summary>
    /// While viewing the latest, asking again is thinned out (the reader reads one full-size image from disk each time it is asked).
    /// Does not ask until 5 ticks have passed since the tick last asked for, and when the run ends, asks once more at the last tick.
    /// </summary>
    [Fact]
    public void ScreenshotPane_InLive_WhileLatest_ShouldAskAgainOnlyEveryFewTicks_AndOnceWhenTheRunEnds()
    {
        using var context = CreateContext(out var store, out var focus);
        var asked = new List<ulong>();
        store.ScreenshotAtSource = (_, tickSeq) =>
        {
            asked.Add(tickSeq);
            return new ScreenshotAsOf(Frame(tickSeq, (byte)tickSeq), ScreenshotAsOfStatus.Available);
        };
        var run = Run();
        run.AdvanceTick(100, At);
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<ScreenshotPane>();

        for (var tick = 101UL; tick <= 105; tick++)
        {
            run.AdvanceTick(tick, At);
            store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        }

        cut.WaitForAssertion(() => Assert.Equal("105", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick")), UnitTimeouts.Hang);
        Assert.Equal([100UL, 105UL], asked);

        run.AdvanceTick(107, At);
        run.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, RunId));

        cut.WaitForAssertion(() => Assert.Equal("107", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick")), UnitTimeouts.Hang);
        Assert.Equal([100UL, 105UL, 107UL], asked);
    }

    /// <summary>While viewing the latest, if the screen is not being captured now (the latest tick is outside the captured intervals), shows the coverage instead of an old image (says why it is not being captured now).</summary>
    [Fact]
    public void ScreenshotPane_InLive_WhileLatest_WithNoFrameNow_ShouldSayTheCaptureState()
    {
        using var context = CreateContext(out var store, out var focus);
        store.ScreenshotAtSource = (_, _) => ScreenshotAsOf.None(ScreenshotAsOfStatus.NotCovered);
        var run = Run();
        run.AdvanceTick(100, At);
        run.ApplyScreenshotCoverage(CoverageKey, new ScreenshotCoverage(CoverageKey, ScreenshotCoverageState.Minimized, "Realtime Debugger", 7, At));
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<ScreenshotPane>();

        Assert.Equal("minimized", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));
        Assert.Contains("Realtime Debugger", cut.Find(".empty-state").TextContent, StringComparison.Ordinal);
    }

    /// <summary>If the intent is on a project outside the run of the Focus, there is no coverage at all. Says "no intent" instead of leaving it blank.</summary>
    [Fact]
    public void ScreenshotPane_InLive_WithNoCoverage_ShouldSayNoIntent()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<ScreenshotPane>();

        Assert.Equal("noIntent", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));
    }

    /// <summary>If no run is selected, there is nothing to ask for coverage. Not mixed with "no intent" (whether there is an intent is unknown).</summary>
    [Fact]
    public void ScreenshotPane_InLive_WithNoFocusedRun_ShouldSayNoRun()
    {
        using var context = CreateContext(out var store, out _);
        store.Add(Run());

        var cut = context.Render<ScreenshotPane>();

        Assert.Equal("noRun", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));
    }

    /// <summary>The one line shown while there is no screen in LIVE moves even when the Focus does not change (coverage is a fact of the run). It is redrawn on a coverage notification.</summary>
    [Fact]
    public void ScreenshotPane_InLive_ShouldFollowCoverageChanges()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<ScreenshotPane>();
        Assert.Equal("noIntent", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));

        run.ApplyScreenshotCoverage(CoverageKey, Capturing("Realtime Debugger"));
        store.Raise(new ObservationChange(ObservationChangeKind.ScreenshotCoverageChanged, RunId));

        cut.WaitForAssertion(
            () => Assert.Equal("capturing", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state")), UnitTimeouts.Hang);
    }

    /// <summary>While pinned in LIVE, draws the as-of image of the pinned tick. Returning to the latest changes it to the image of the latest tick.</summary>
    [Fact]
    public void ScreenshotPane_InLive_WhilePinned_ShouldDrawTheFrameAsOfThePinnedTick_AndTheLatestFrame_OnFollow()
    {
        using var context = CreateContext(out var store, out var focus);
        store.ScreenshotAtSource = (_, tickSeq) => new ScreenshotAsOf(Frame(tickSeq - 3, 1), ScreenshotAsOfStatus.Available);
        var run = Run();
        run.AdvanceTick(100, At);
        run.ApplyScreenshotCoverage(CoverageKey, Capturing("Realtime Debugger"));
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<ScreenshotPane>();
        Assert.Equal("97", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick"));

        focus.SeekTo(50);

        cut.WaitForAssertion(
            () =>
            {
                var pane = cut.Find("[data-pane-content=Screen]");
                Assert.Equal("frame", pane.GetAttribute("data-screenshot-state"));
                Assert.Equal("47", pane.GetAttribute("data-screenshot-tick"));
                Assert.Equal(ScreenshotProjection.DataUri(new byte[] { 1 }), cut.Find("img").GetAttribute("src"));
            },
            UnitTimeouts.Hang);

        focus.ReturnToLatest();

        cut.WaitForAssertion(
            () => Assert.Equal("97", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick")), UnitTimeouts.Hang);
    }

    /// <summary>Even while pinned in LIVE, if the run has no screen history, does not say "not included in the Recording" but tells it by the coverage (such as no intent).</summary>
    [Fact]
    public void ScreenshotPane_InLive_WhilePinned_WithNoHistory_ShouldSayTheCaptureState()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        run.AdvanceTick(100, At);
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        focus.SeekTo(50);

        var cut = context.Render<ScreenshotPane>();

        Assert.Equal("noIntent", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));
    }

    /// <summary>In a Recording, draws the as-of image of the tick of the Focus, with its tick and real time (the tick is that of the image found).</summary>
    [Fact]
    public void ScreenshotPane_InRecording_ShouldDrawTheFrameAsOfTheFocusedTick()
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 1, to: 100);
        source.ScreenshotAtSource = (_, _, tickSeq) => new ScreenshotAsOf(Frame(tickSeq - 3, 1), ScreenshotAsOfStatus.Available);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: 50);

        var cut = context.Render<ScreenshotPane>();

        var pane = cut.Find("[data-pane-content=Screen]");
        Assert.Equal("frame", pane.GetAttribute("data-screenshot-state"));
        Assert.Equal("47", pane.GetAttribute("data-screenshot-tick"));
        Assert.Equal(ScreenshotProjection.DataUri(new byte[] { 1 }), cut.Find("img").GetAttribute("src"));
        Assert.Empty(cut.FindAll(".empty-state"));
    }

    /// <summary>If the Focus points to no tick, the end of the record (fitted into the range by the same rule as the Seek Policy).</summary>
    [Fact]
    public void ScreenshotPane_InRecording_ShouldFallBackToTheEndOfTheRecording()
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 10, to: 90);
        var asked = new List<ulong>();
        source.ScreenshotAtSource = (_, _, tickSeq) =>
        {
            asked.Add(tickSeq);
            return ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);
        };
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: null);

        context.Render<ScreenshotPane>();

        Assert.Equal([90UL], asked);
    }

    /// <summary>When seeking, the screen follows too (there is no new Policy; it only rides on the change of the Focus).</summary>
    [Fact]
    public void ScreenshotPane_InRecording_ShouldFollowTheCursor_WhenSeeking()
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 1, to: 100);
        source.ScreenshotAtSource = (_, _, tickSeq) => new ScreenshotAsOf(Frame(tickSeq, (byte)tickSeq), ScreenshotAsOfStatus.Available);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: 20);

        var cut = context.Render<ScreenshotPane>();
        Assert.Equal("20", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick"));

        focus.SeekTo(70);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("70", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick"));
                Assert.Equal(ScreenshotProjection.DataUri(new byte[] { 70 }), cut.Find("img").GetAttribute("src"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>The reason there is no screen is shown by the empty state (not added to any count). There are 4 kinds: was not capturing / none at or before this tick / not included / captured but cannot be read.</summary>
    [Theory]
    [InlineData(ScreenshotAsOfStatus.NotCovered, "notCovered")]
    [InlineData(ScreenshotAsOfStatus.BeforeWindow, "beforeFirst")]
    [InlineData(ScreenshotAsOfStatus.NoHistory, "notIncluded")]
    [InlineData(ScreenshotAsOfStatus.Unreadable, "unreadable")]
    public void ScreenshotPane_InRecording_ShouldShowAnEmptyState_WhenThereIsNoFrame(ScreenshotAsOfStatus status, string expected)
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 1, to: 100);
        source.ScreenshotAtSource = (_, _, _) => ScreenshotAsOf.None(status);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: 50);

        var cut = context.Render<ScreenshotPane>();

        var pane = cut.Find("[data-pane-content=Screen]");
        Assert.Equal(expected, pane.GetAttribute("data-screenshot-state"));
        Assert.False(pane.HasAttribute("data-screenshot-tick"));
        Assert.Empty(cut.FindAll("img"));
        Assert.NotEmpty(cut.FindAll(".empty-state"));
    }

    /// <summary>If the index has unreadable lines, a notice bar adds that even while the screen is drawn (the answer may differ by those lines).</summary>
    [Fact]
    public void ScreenshotPane_InRecording_ShouldNoteUnreadableIndexLines()
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 1, to: 100);
        source.ScreenshotAtSource = (_, _, tickSeq) => new ScreenshotAsOf(Frame(tickSeq, 1), ScreenshotAsOfStatus.Available, UnreadableLines: 2);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: 50);

        var cut = context.Render<ScreenshotPane>();

        Assert.Contains("2 lines", cut.Find("[data-notice='screenshotIndexUnreadableLines']").TextContent);
        Assert.NotEmpty(cut.FindAll("img"));
    }

    /// <summary>While the Focus has no run in a Recording, there is nothing to ask. Does not say "this Recording has no screens".</summary>
    [Fact]
    public void ScreenshotPane_InRecording_WithNoFocusedRun_ShouldSayNoRun()
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 1, to: 100);
        var asked = 0;
        source.ScreenshotAtSource = (_, _, _) =>
        {
            asked++;
            return ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);
        };
        focus.EnterRecording(RecordingId, runId: null, buildId: null, fileIndex: null, null, null, tickSeq: 50);

        var cut = context.Render<ScreenshotPane>();

        Assert.Equal("noRun", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));
        Assert.Equal(0, asked);
    }

    /// <summary>A debugger that cannot capture (no capture implementation, no output location, capture has stopped) says that first even if there is an intent (not to be read as "no intent" or "no window").</summary>
    [Theory]
    [InlineData(ScreenshotCaptureAvailability.NotSupported, "this environment")]
    [InlineData(ScreenshotCaptureAvailability.NoOutput, ".rtd")]
    [InlineData(ScreenshotCaptureAvailability.Stopped, "failure")]
    public void ScreenshotPane_InLive_ShouldSayItCannotCapture(ScreenshotCaptureAvailability availability, string expected)
    {
        using var context = CreateContext(out var store, out var focus);
        store.ScreenshotCaptureAvailability = availability;
        var run = Run();
        run.ApplyScreenshotCoverage(CoverageKey, Capturing("Realtime Debugger"));
        store.Add(run);
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<ScreenshotPane>();

        Assert.Equal("unavailable", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-state"));
        Assert.Contains(expected, cut.Find(".empty-state").TextContent);
    }

    /// <summary>Live ticks do not change the screen of a Recording (the data URI of one full-size image is not assembled again every tick).</summary>
    [Fact]
    public void ScreenshotPane_InRecording_ShouldNotAskTheStoreAgain_WhenLiveRunsTick()
    {
        using var context = CreateContext(out var store, out var focus);
        var source = OpenRecording(store, from: 1, to: 100);
        var asked = 0;
        source.ScreenshotAtSource = (_, _, tickSeq) =>
        {
            asked++;
            return new ScreenshotAsOf(Frame(tickSeq, 1), ScreenshotAsOfStatus.Available);
        };
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: 50);

        var cut = context.Render<ScreenshotPane>();
        Assert.Equal(1, asked);

        // Seek after inserting a tick notification. By the time the result of the seek is drawn, the tick notification has been processed too
        // (both go through the same scheduler and join, in order, one cycle of the renderer), so the number of times it asked again tells.
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        focus.SeekTo(51);

        cut.WaitForAssertion(() => Assert.Equal("51", cut.Find("[data-pane-content=Screen]").GetAttribute("data-screenshot-tick")), UnitTimeouts.Hang);
        Assert.Equal(2, asked);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }

    /// <summary>Puts a Recording with the recorded range <c>[from, to]</c> in the opened state, and returns the stub that supplies its history.</summary>
    private static StubRecordingHistorySource OpenRecording(StubObservationState store, ulong from, ulong to)
    {
        var source = new StubRecordingHistorySource();
        store.OpenedRecording =new OpenedRecordingState(
            Recording(from, to),
            [Run()],
            new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(),
            source);
        return source;
    }

    /// <summary>A run without projects (`Screenshot` is in the run dimension, so the screen can be looked up even without a snapshot).</summary>
    private static RunState Run() =>
        new(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));

    private static RecordingSummary Recording(ulong fromTickSeq, ulong toTickSeq) =>
        new(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 4242, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, fromTickSeq, toTickSeq, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);

    private static readonly ScreenshotCoverageKey CoverageKey = new(RunId, "src/App");

    private static ScreenshotCoverage Capturing(string targetTitle) =>
        new(CoverageKey, ScreenshotCoverageState.Capturing, targetTitle, 7, At);

    private static ScreenshotFrame Frame(ulong tickSeq, byte content) => new(tickSeq, At, 1280, 720, new[] { content });
}
