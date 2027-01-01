using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Toolbar;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.State.Arrangement;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using static RealtimeDebugger.Tests.Unit.UI.Toolbar.ToolbarPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>The toolbar (unit tests): disabling and pending of Freeze, request → rereading the list, the request to stop the debugger itself and its confirmation, the Recordings list opened by the read source button, the order, and the position in time. The handling of the list (switching the read source and carrying over) is in <c>ToolbarPaneRecordingsTests</c>.</summary>
public sealed class ToolbarPaneTests
{
    private const string RecordingId = "2026-09-09_120000";

    /// <summary>Without an output location, Freeze cannot be clicked, and the reason is in the hover (state type; does not show a failure after the click).</summary>
    [Fact]
    public void Freeze_ShouldBeDisabled_WhenRtdRootIsUnavailable()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.RtdRoot = RtdRootState.Unavailable;
        var cut = Render(context);

        var freeze = cut.Find("[data-toolbar-action=freeze]");
        Assert.True(freeze.HasAttribute("disabled"));
        Assert.NotEmpty(freeze.GetAttribute("title")!);
        Assert.Empty(requests.FreezeCalls);
    }

    /// <summary>The group names and the icon-only menu button have a hover. The icon of the button has the same text, because its own title is what shows over the icon.</summary>
    [Fact]
    public void GroupNamesAndMenu_ShouldHaveHovers()
    {
        using var context = CreateContext(out _, out _, out _);
        var cut = Render(context);

        var names = cut.FindAll(".toolbar-group-name");
        Assert.Equal(3, names.Count);
        Assert.All(names, name => Assert.NotEmpty(name.GetAttribute("title")!));
        var menu = cut.Find("[data-toolbar-action=menu]");
        Assert.Equal("Open the menu of rarely used actions, such as stopping the debugger", menu.GetAttribute("title"));
        Assert.Equal("Open the menu of rarely used actions, such as stopping the debugger", menu.QuerySelector("title")!.TextContent);
    }

    /// <summary>
    /// Freeze is a request, and `Saving…` while requesting (data-pending keeps a second click from being added). On success it returns to `Freeze`, and
    /// does not reread the list itself: the debugger tells every window that the Recordings changed.
    /// That it was saved is told by a count on the Recording segment, which does not go away with time: it stays until the list is opened.
    /// Freeze does not open the Recording.
    /// </summary>
    [Fact]
    public void Freeze_ShouldSaySaving_ThenCountTheNewRecordingOnTheSegment_UntilTheListIsOpened()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        store.RecordingList.Add(Recording("2026-09-09_100000", from: 1, to: 9));
        var pending = new TaskCompletionSource<FreezeResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.FreezeHandler = _ => pending.Task;
        var cut = Render(context);
        const string Freeze = "[data-toolbar-action=freeze]";
        const string New = "[data-toolbar-action=recordings] [data-new-recordings]";
        Assert.Equal(("idle", "Freeze"), (cut.Find(Freeze).GetAttribute("data-freeze-state"), cut.Find(Freeze).TextContent));
        Assert.Empty(cut.FindAll(New));

        cut.Find(Freeze).Click();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(Freeze).GetAttribute("data-pending")), UnitTimeouts.Hang);
        Assert.Equal(("saving", "Saving…"), (cut.Find(Freeze).GetAttribute("data-freeze-state"), cut.Find(Freeze).TextContent));
        Assert.True(cut.Find(Freeze).HasAttribute("disabled"));
        Assert.Single(requests.FreezeCalls);

        store.SaveRecording(Recording(RecordingId, from: 1, to: 9));
        pending.SetResult(Frozen(RecordingId));

        cut.WaitForAssertion(
            () =>
            {
                Assert.Null(cut.Find(Freeze).GetAttribute("data-pending"));
                Assert.Equal(0, store.RefreshCount);
                Assert.Equal(("idle", "Freeze"), (cut.Find(Freeze).GetAttribute("data-freeze-state"), cut.Find(Freeze).TextContent));
                Assert.Equal(("1", "1 new"), (cut.Find(New).GetAttribute("data-new-recordings"), cut.Find(New).TextContent));
            },
            UnitTimeouts.Hang);
        Assert.Null(cut.Find(Freeze).GetAttribute("data-freeze-failed"));
        Assert.NotEmpty(cut.Find(New).GetAttribute("title")!);
        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Empty(store.OpenCalls);

        // Time does not take the count away.
        Clock(context).Advance(TimeSpan.FromMinutes(10));
        store.Raise(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Equal("1 new", cut.Find(New).TextContent), UnitTimeouts.Hang);

        cut.Find("[data-toolbar-action=recordings]").Click();

        // Seen in the list: the count goes, and the row saved since the last look carries the mark (the older row does not).
        cut.WaitForAssertion(
            () =>
            {
                Assert.Empty(cut.FindAll(New));
                Assert.Equal("new", cut.Find($"[data-recording-id='{RecordingId}'] [data-recording-new]").TextContent);
            },
            UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-recording-id='2026-09-09_100000'] [data-recording-new]"));

        cut.Find("[data-recordings-action=close]").Click();
        cut.Find("[data-toolbar-action=recordings]").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, store.RefreshCount), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-recording-new]"));
        Assert.Empty(cut.FindAll(New));
    }

    private static FreezeResult Frozen(string recordingId) =>
        new(@"C:\repo\.rtd\recordings\" + recordingId, new RecordingSummary(recordingId, DateTimeOffset.UnixEpoch, null, []));

    /// <summary>If the request did not arrive (an exception), only a mark (the toolbar has no notice bar). The pane does not crash.</summary>
    [Fact]
    public void Freeze_ShouldMarkFailure_WhenTheRequestThrows()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        requests.FreezeHandler = _ => Task.FromException<FreezeResult?>(new InvalidOperationException("boom"));
        var cut = Render(context);

        cut.Find("[data-toolbar-action=freeze]").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-toolbar-action=freeze]").GetAttribute("data-freeze-failed")), UnitTimeouts.Hang);
        Assert.Equal(0, store.RefreshCount);
    }

    /// <summary>The stop item is inside the menu (⋯) and asks for confirmation. If cancelled it does not request, if confirmed it requests just once, and after that it cannot be clicked.</summary>
    [Fact]
    public void Stop_ShouldAskFirst_ThenRequestShutdownOnce_WhenConfirmed()
    {
        using var context = CreateContext(out var requests, out _, out _);
        var cut = Render(context);

        OpenMenu(cut);
        cut.Find("[data-toolbar-action=stop]").Click();
        Assert.NotEmpty(cut.Find("[data-confirm-message]").TextContent);
        cut.Find("[data-confirm-action=cancel]").Click();

        Assert.Empty(cut.FindAll("[data-confirm=open]"));
        Assert.Equal(0, requests.ShutdownCalls);

        OpenMenu(cut);
        cut.Find("[data-toolbar-action=stop]").Click();
        cut.Find("[data-confirm-action=confirm]").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, requests.ShutdownCalls), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-confirm=open]"));
        // The response to the request runs a redraw, so the click that opens the menu can race with it (read after seeing it open).
        cut.WaitForAssertion(() =>
        {
            OpenMenu(cut);
            var stop = cut.Find("[data-toolbar-action=stop]");
            Assert.Equal("true", stop.GetAttribute("data-stop-requested"));
            Assert.True(stop.HasAttribute("disabled"));
        }, UnitTimeouts.Hang);
    }

    /// <summary>On a host that has no way to stop, a mark and a hover tell that the request was not accepted (does not pretend to have stopped).</summary>
    [Fact]
    public void Stop_ShouldMarkUnavailable_WhenTheHostDoesNotStopOnRequest()
    {
        using var context = CreateContext(out var requests, out _, out _);
        requests.AcceptsShutdown = false;
        var cut = Render(context);

        OpenMenu(cut);
        cut.Find("[data-toolbar-action=stop]").Click();
        cut.Find("[data-confirm-action=confirm]").Click();

        OpenMenu(cut);
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-toolbar-action=stop]").GetAttribute("data-stop-unavailable")), UnitTimeouts.Hang);
        var stop = cut.Find("[data-toolbar-action=stop]");
        Assert.Null(stop.GetAttribute("data-stop-requested"));
        Assert.False(stop.HasAttribute("disabled"));
        Assert.Equal(new EnglishUiText().StopDebuggerUnavailable, stop.GetAttribute("title"));
    }

    /// <summary>
    /// The read source is the connected segments `LIVE │ Recording ▾`. In LIVE the LIVE segment is selected, and the Recording segment says `Recording` if no record has been viewed yet.
    /// Clicking the Recording segment opens the list (popover), and the read source does not change. The LIVE segment only closes the list if already LIVE. The close button closes it too.
    /// Without an output location, the Recording segment cannot be clicked (there are no records).
    /// </summary>
    [Fact]
    public void ModeChoice_ShouldOpenTheRecordingsList_FromTheRecordingPiece()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var cut = Render(context);

        Assert.Equal(["true", "false"], cut.FindAll("[data-toolbar-action=live], [data-toolbar-action=recordings]").Select(piece => piece.GetAttribute("data-selected")));
        Assert.Equal("LIVE", cut.Find("[data-toolbar-action=live]").TextContent.Replace("●", string.Empty).Trim());
        Assert.Equal("Recording", cut.Find("[data-toolbar-action=recordings] .toolbar-mode-label").TextContent);
        Assert.Equal("false", cut.Find("[data-toolbar-action=recordings]").GetAttribute("data-expanded"));
        Assert.Empty(cut.FindAll("[data-recordings=open]"));

        cut.Find("[data-toolbar-action=recordings]").Click();

        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Equal("true", cut.Find("[data-toolbar-action=recordings]").GetAttribute("data-expanded"));
        Assert.NotNull(cut.Find("[data-recordings=open] [data-pane-content=Recordings]"));

        cut.Find("[data-toolbar-action=live]").Click();

        Assert.Empty(cut.FindAll("[data-recordings=open]"));
        Assert.Equal(FocusMode.Live, focus.Mode);

        cut.Find("[data-toolbar-action=recordings]").Click();
        cut.Find("[data-recordings-action=close]").Click();
        Assert.Empty(cut.FindAll("[data-recordings=open]"));

        store.RtdRoot = RtdRootState.Unavailable;
        cut.Render();
        Assert.True(cut.Find("[data-toolbar-action=recordings]").HasAttribute("disabled"));
        Assert.False(cut.Find("[data-toolbar-action=live]").HasAttribute("disabled"));
    }

    /// <summary>
    /// While viewing a Recording, the Recording segment is selected and filled with a color different from the selected mark (emphasis). Its text keeps the word `Recording` and adds the freeze time (only the time if today, with the date if another day).
    /// Even after returning to LIVE, it keeps showing the time of the record viewed last.
    /// </summary>
    [Fact]
    public void ModeChoice_ShouldNameTheRecordingByItsFrozenTime_AndKeepTheLastOneAfterReturningToLive()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var today = new RecordingSummary("today", new DateTimeOffset(2026, 9, 9, 8, 15, 0, TimeSpan.Zero), null, []);
        var earlier = new RecordingSummary("earlier", new DateTimeOffset(2026, 9, 1, 23, 5, 9, TimeSpan.Zero), null, []);
        store.RecordingList.AddRange([today, earlier]);
        var cut = Render(context);
        string Label() => cut.Find("[data-toolbar-action=recordings] .toolbar-mode-label").TextContent;

        focus.EnterRecording("today", runId: null, buildId: null, fileIndex: null, methodIndex: null, statementId: null, tickSeq: null);
        cut.WaitForAssertion(() => Assert.Equal("Recording · 08:15:00", Label()), UnitTimeouts.Hang);
        var piece = cut.Find("[data-toolbar-action=recordings]");
        Assert.Equal("true", piece.GetAttribute("data-selected"));
        Assert.Contains("tool-button-emphasized", piece.ClassList);
        Assert.DoesNotContain("tool-button-emphasized", cut.Find("[data-toolbar-action=live]").ClassList);
        // While in a Recording, LIVE is the way back (in the color of the state it leaves).
        Assert.Equal("emphasized", cut.Find("[data-toolbar-action=live]").GetAttribute("data-way-back"));
        Assert.False(piece.HasAttribute("data-way-back"));

        focus.EnterRecording("earlier", runId: null, buildId: null, fileIndex: null, methodIndex: null, statementId: null, tickSeq: null);
        cut.WaitForAssertion(() => Assert.Equal("Recording · 2026-09-01 23:05:09", Label()), UnitTimeouts.Hang);

        cut.Find("[data-toolbar-action=live]").Click();
        cut.WaitForAssertion(() => Assert.Equal(FocusMode.Live, focus.Mode), UnitTimeouts.Hang);
        Assert.Equal("Recording · 2026-09-01 23:05:09", Label());
        Assert.False(cut.Find("[data-toolbar-action=live]").HasAttribute("data-way-back"));
        Assert.Equal("false", cut.Find("[data-toolbar-action=recordings]").GetAttribute("data-selected"));
    }

    /// <summary>The `Latest` of time is shown only while pinned, and clicking it returns the position in time to the latest like the `Latest` of the Timeline (releases the pin).</summary>
    [Fact]
    public void Latest_ShouldAppearWhilePinned_AndReturnToTheLatest()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var buildId = Guid.NewGuid();
        var live = Run(Guid.NewGuid(), buildId, "live-app");
        live.AdvanceTick(1_000, DateTimeOffset.UnixEpoch);
        store.Add(live);
        focus.SelectFile(live.RunId, buildId, fileIndex: 0);
        var cut = Render(context);
        Assert.Empty(cut.FindAll("[data-toolbar-action=latest]"));

        focus.SeekTo(900);
        cut.WaitForAssertion(() => Assert.Equal("Latest", cut.Find("[data-toolbar-action=latest]").TextContent), UnitTimeouts.Hang);
        Assert.Equal("ordinary", cut.Find("[data-toolbar-action=latest]").GetAttribute("data-way-back"));

        cut.Find("[data-toolbar-action=latest]").Click();

        Assert.False(focus.IsPinned);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-toolbar-action=latest]")), UnitTimeouts.Hang);
    }

    /// <summary>Even if the list part cannot be drawn, it is caught only inside the list (the toolbar and the way to close the popover stay).</summary>
    [Fact]
    public void RecordingsList_ShouldFailAlone_WhenItCannotRender()
    {
        using var context = CreateContext(out _, out _, out var store);
        // Without the copy of the count, only the list part throws when drawing.
        store.OpenedRecordingUsage = null!;
        var cut = Render(context);

        cut.Find("[data-toolbar-action=recordings]").Click();

        Assert.NotNull(cut.Find("[data-recordings=open] [data-notice=renderFailed]"));
        Assert.NotNull(cut.Find("[data-toolbar-action=freeze]"));
        cut.Find("[data-recordings-action=close]").Click();
        Assert.Empty(cut.FindAll("[data-recordings=open]"));
    }

    /// <summary>
    /// The order is Data (read source, Freeze), Time (position in time), quick jump in the center, and Panes (arrangement, menu) on the right. Each group has a small name in front.
    /// About and stop are only in the menu (and the arrangement items for when it is narrow and the arrangement is hidden). Not shown until opened. Choosing an item or clicking outside closes it.
    /// </summary>
    [Fact]
    public void Toolbar_ShouldGroup_DataTimeAndPanes_AndKeepAboutAndStopInTheMenu()
    {
        using var context = CreateContext(out _, out _, out _);
        var cut = Render(context);
        IEnumerable<string> Order() => cut.FindAll("[data-pane-content=Toolbar] [data-toolbar-action], [data-pane-content=Toolbar] [data-time-position]")
            .Select(element => element.GetAttribute("data-toolbar-action") ?? "time")
            .Where(action => action != "arrangement");

        Assert.Equal(["live", "recordings", "freeze", "time", "quick-jump", "menu"], Order());
        Assert.Equal([("data", "Data"), ("time", "Time"), ("panes", "Panes")], cut.FindAll("[data-toolbar-group]").Select(group => (group.GetAttribute("data-toolbar-group"), group.QuerySelector(".toolbar-group-name")!.TextContent)));
        // The menu acts on the whole app (About, stop), so it belongs to no group.
        Assert.Null(cut.Find("[data-toolbar-action=menu]").Closest("[data-toolbar-group]"));

        OpenMenu(cut);
        Assert.Equal("true", cut.Find("[data-toolbar-action=menu]").GetAttribute("data-expanded"));
        Assert.Equal(["live", "recordings", "freeze", "time", "quick-jump", "menu", "arrangement-menu", "arrangement-menu", "about", "stop"], Order());

        cut.Find(".toolbar-menu-backdrop").Click();
        Assert.Empty(cut.FindAll("[data-toolbar-menu=open]"));

        OpenMenu(cut);
        cut.Find("[data-toolbar-action=about]").Click();
        Assert.Empty(cut.FindAll("[data-toolbar-menu=open]"));
        Assert.NotNull(cut.Find("[data-about=open]"));
    }

    /// <summary>Switching the arrangement: lists the built-in arrangements between quick jump and the menu, and marks the current one. Clicking one selects it (clicking the same one changes nothing).</summary>
    [Fact]
    public void ArrangementButtons_ShouldSelectTheArrangement_AndMarkTheCurrentOne()
    {
        using var context = CreateContext(out _, out _, out _);
        var state = context.Services.GetRequiredService<PaneArrangementState>();
        var cut = Render(context);
        IEnumerable<(string?, string?, string)> Buttons() => cut.FindAll("[data-toolbar-action=arrangement]")
            .Select(button => (button.GetAttribute("data-arrangement"), button.GetAttribute("data-selected"), button.TextContent.Trim()));

        Assert.Equal([("code", "true", "Code"), ("trace", "false", "Trace")], Buttons());
        var actions = cut.FindAll("[data-pane-content=Toolbar] [data-toolbar-action]").Select(element => element.GetAttribute("data-toolbar-action")).ToList();
        Assert.Equal(actions.IndexOf("quick-jump") + 1, actions.IndexOf("arrangement"));
        Assert.Equal(actions.LastIndexOf("arrangement") + 1, actions.IndexOf("menu"));

        cut.Find("[data-arrangement=trace]").Click();

        Assert.Same(PaneArrangements.Trace, state.Selected);
        Assert.Equal([("code", "false", "Code"), ("trace", "true", "Trace")], Buttons());

        var changes = 0;
        state.Changed += () => changes++;
        cut.Find("[data-toolbar-action=arrangement][data-arrangement=trace]").Click();
        Assert.Equal(0, changes);

        // The menu items used when it is narrow and hidden from the bar also select the arrangement, and close the menu.
        OpenMenu(cut);
        Assert.Equal(["false", "true"], cut.FindAll("[data-toolbar-action=arrangement-menu]").Select(item => item.GetAttribute("aria-checked")));
        cut.Find("[data-toolbar-action=arrangement-menu][data-arrangement=code]").Click();
        Assert.Same(PaneArrangements.Code, state.Selected);
        Assert.Empty(cut.FindAll("[data-toolbar-menu=open]"));
    }

    /// <summary>The toolbar shows only the read source and the position in time (runs are selected in the heading of the Explorer).</summary>
    [Fact]
    public void Toolbar_ShouldNotShowRuns()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var live = Run(Guid.NewGuid(), Guid.NewGuid(), "live-app");
        store.Add(live);
        focus.SwitchRun(live.RunId);

        var cut = Render(context);

        Assert.Empty(cut.FindAll("[data-run-id]"));
        Assert.Null(cut.Find("[data-pane-content=Toolbar]").GetAttribute("data-total-runs"));
    }

    /// <summary>
    /// The position in time is shown apart from the read source. `Latest` if latest; the tick and the distance from the latest if pinned. While pinned in LIVE the remaining window is added, with a mark when it falls below 30 seconds.
    /// </summary>
    [Fact]
    public void TimePosition_ShouldSayLatest_ThenThePinnedTick_WithTheWindowLeft()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var buildId = Guid.NewGuid();
        var live = Run(Guid.NewGuid(), buildId, "live-app");
        live.AdvanceTick(1_000, DateTimeOffset.UnixEpoch);
        store.Add(live);
        // The window can hold 3,000 ticks that had activity. There are 50 from tick 900 on, so tick 900 leaves the window when 2,951 more have come in (= 295.1 seconds).
        var capacity = 3_000;
        store.ActivityTickHistorySource = (_, _, from, to) => new ActivityTickHistory(
            from, to, [.. Enumerable.Range(951, 50).Select(tick => new ActivityDiff((ulong)tick, DateTimeOffset.UnixEpoch, [1]))], retainedFromTickSeq: 0, latestObservedTickSeq: 1_000, capacity);
        focus.SelectFile(live.RunId, buildId, fileIndex: 0);
        var cut = Render(context);

        var time = cut.Find(".toolbar-time");
        Assert.Equal("latest", time.GetAttribute("data-time-position"));
        Assert.Equal("Latest", time.TextContent.Trim());

        focus.SeekTo(900);

        cut.WaitForAssertion(
            () =>
            {
                var pinned = cut.Find(".toolbar-time");
                Assert.Equal("pinned", pinned.GetAttribute("data-time-position"));
                Assert.Equal("900", pinned.GetAttribute("data-pinned-tick"));
                Assert.Equal("◆ tick 900", cut.Find(".toolbar-time-tick").TextContent);
                Assert.Equal("· 10.0 s ago", cut.Find(".toolbar-time-behind").TextContent);
                Assert.Equal("295", cut.Find("[data-window-left]").GetAttribute("data-window-left"));
                Assert.Equal("window left 4:55", cut.Find("[data-window-left]").TextContent);
                Assert.False(pinned.HasAttribute("data-window-low"));
            },
            UnitTimeouts.Hang);

        // The window is small, and the remainder falls below 30 seconds (300 - 50 + 1 = 251 ticks = 25.1 seconds).
        capacity = 300;
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, live.RunId));
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find(".toolbar-time").GetAttribute("data-window-low")), UnitTimeouts.Hang);

        // The window of an ended run cannot be read. The remainder is not shown (the Seek Policy releases the pin).
        live.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, live.RunId));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-window-left]")), UnitTimeouts.Hang);
    }

    private static RunState Run(Guid runId, Guid buildId, string label)
    {
        var run = new RunState(runId, new RunSummary(1, "App.exe", "DEV-01", "App", label, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(buildId, () => new RunProjectState(buildId, "App", InstrumentationMapFactory.Map(buildId: buildId, files: [InstrumentationMapFactory.File("A.cs")]), ProjectSourceSnapshot.Unknown));
        return run;
    }

    private static ManualTimeProvider Clock(BunitContext context) => (ManualTimeProvider)context.Services.GetRequiredService<TimeProvider>();

    // Opens the menu of rarely used operations (About, stop) (does nothing if it is open).
    private static void OpenMenu(IRenderedComponent<ToolbarPane> cut)
    {
        if (cut.FindAll("[data-toolbar-menu=open]").Count == 0)
        {
            cut.Find("[data-toolbar-action=menu]").Click();
        }
    }
}
