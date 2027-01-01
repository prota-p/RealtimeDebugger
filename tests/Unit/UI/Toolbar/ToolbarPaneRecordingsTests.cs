using RealtimeDebugger.Tests.Fixtures.Protocol;
using Bunit;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Toolbar;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Toolbar.ToolbarPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>The handling of the Recordings list opened by the toolbar: rereading when opened, clicking a row / the LIVE segment → the read source changes and the popover closes, the notice bar for cannot open, closing, and when there is no output location. For how it is drawn, see RecordingsListViewTests.</summary>
public sealed class ToolbarPaneRecordingsTests
{
    /// <summary>
    /// The list has only saved records, newest on top (the way back to LIVE is the toolbar segment). The length per run is the number of ticks, loaded rows have data-opened, and
    /// clicking a row enters either kind. The only row action is Close at the right edge of a loaded row. Rereads when the list is opened.
    /// </summary>
    [Fact]
    public void RecordingsList_ShouldListRecordings_NewestFirst_AndRefreshWhenOpened()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.RecordingList.Add(Recording("2026-09-09_100000", from: 10, to: 19));
        store.RecordingList.Add(Recording("2026-09-09_110000", from: 100, to: 300));
        store.OpenedRecording = Opened(Recording("2026-09-09_100000", 10, 19));
        var cut = Render(context);
        Assert.Equal(0, store.RefreshCount);

        OpenRecordings(cut);

        var rows = cut.FindAll("[data-recording-row]");
        Assert.Equal(["2026-09-09_110000", "2026-09-09_100000"], rows.Select(row => row.GetAttribute("data-recording-id")));
        Assert.Equal(["false", "true"], rows.Select(row => row.GetAttribute("data-opened")));
        Assert.All(rows, row => Assert.Null(row.GetAttribute("data-viewing")));
        Assert.Equal("201", rows[0].QuerySelector("[data-run-id]")!.GetAttribute("data-tick-count"));
        Assert.Empty(cut.FindAll("[data-live-row]"));
        Assert.All(rows, row => Assert.Equal("button", row.GetAttribute("role")));
        Assert.Empty(rows[0].QuerySelectorAll("[data-recording-action]"));
        Assert.Equal(["close"], rows[1].QuerySelectorAll("[data-recording-action]").Select(action => action.GetAttribute("data-recording-action")));
        Assert.All(cut.FindAll("[data-recording-action]"), action => Assert.NotEmpty(action.GetAttribute("title")!));
        cut.WaitForAssertion(() => Assert.Equal(1, store.RefreshCount), UnitTimeouts.Hang);
    }

    /// <summary>
    /// Recordings are chosen by the checkbox of a row or all at once, and deleted after one confirmation that tells how many.
    /// Choosing does not enter the row. The one loaded in this window and one being written cannot be chosen, and "all" leaves them out.
    /// Cancelling deletes nothing. After deleting, the list is reread and the rows are gone.
    /// </summary>
    [Fact]
    public void RecordingsList_ShouldDeleteTheChosenRecordings_AfterOneConfirmation()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        store.RecordingList.Add(Recording("2026-09-09_090000", from: 1, to: 9));
        store.RecordingList.Add(Recording("2026-09-09_100000", from: 10, to: 19));
        store.RecordingList.Add(Recording("2026-09-09_110000", from: 100, to: 300));
        store.UnreadableRecordingList.Add(new UnreadableRecording("2026-09-09_120000", UnreadableRecordingReason.Writing));
        store.UnreadableRecordingList.Add(new UnreadableRecording("2026-09-08_broken", UnreadableRecordingReason.Broken));
        store.OpenedRecording = Opened(Recording("2026-09-09_100000", 10, 19));
        var cut = Render(context);
        OpenRecordings(cut);
        cut.WaitForAssertion(() => Assert.Equal(1, store.RefreshCount), UnitTimeouts.Hang);

        Assert.Equal("0", cut.Find("[data-recording-action=delete]").GetAttribute("data-selected-count"));
        Assert.True(cut.Find("[data-recording-action=delete]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-recording-id='2026-09-09_100000'] [data-recording-select]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-recording-id='2026-09-09_120000'] [data-recording-select]").HasAttribute("disabled"));
        Assert.NotEmpty(cut.Find("[data-recording-id='2026-09-09_100000'] [data-recording-select]").GetAttribute("title")!);

        cut.Find("[data-recording-id='2026-09-09_110000'] [data-recording-select]").Change(true);

        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Empty(store.OpenCalls);
        Assert.Equal("Delete 1…", cut.Find("[data-recording-action=delete]").TextContent.Trim());

        cut.Find("[data-recording-select-all]").Change(true);

        // The broken one is gathered at the end (not shown until expanded) but is chosen too, and the confirmation says so.
        Assert.Equal("3", cut.Find("[data-recording-action=delete]").GetAttribute("data-selected-count"));
        Assert.Equal("true", cut.Find("[data-recording-select-all]").GetAttribute("data-recording-select-all"));
        Assert.Equal("false", cut.Find("[data-recording-id='2026-09-09_100000'] [data-recording-select]").GetAttribute("data-recording-select"));

        cut.Find("[data-recording-action=delete]").Click();

        var message = cut.Find("[data-recordings-delete-confirm] [data-confirm-message]").TextContent;
        Assert.StartsWith("Delete 3 recordings", message, StringComparison.Ordinal);
        Assert.Contains("1 of them can't be opened", message, StringComparison.Ordinal);
        Assert.Contains("can't be undone", message, StringComparison.Ordinal);
        Assert.Empty(store.DeleteCalls);

        cut.Find("[data-recordings-delete-confirm] [data-confirm-action=cancel]").Click();

        Assert.Empty(cut.FindAll("[data-recordings-delete-confirm]"));
        Assert.Empty(store.DeleteCalls);
        Assert.Equal("3", cut.Find("[data-recording-action=delete]").GetAttribute("data-selected-count"));

        cut.Find("[data-recording-action=delete]").Click();
        cut.Find("[data-recordings-delete-confirm] [data-confirm-action=confirm]").Click();

        cut.WaitForAssertion(
            () => Assert.Equal(["2026-09-09_100000", "2026-09-09_120000"], cut.FindAll("[data-recording-row]").Select(row => row.GetAttribute("data-recording-id")).Order()),
            UnitTimeouts.Hang);
        Assert.Equal(["2026-09-09_110000", "2026-09-09_090000", "2026-09-08_broken"], store.DeleteCalls);
        // Every delete succeeded, so the pane does not reread: the debugger tells every window (only the reread on opening the list was asked for).
        Assert.Equal(1, store.RefreshCount);
        Assert.Equal("0", cut.Find("[data-recording-action=delete]").GetAttribute("data-selected-count"));
        Assert.Empty(cut.FindAll("[data-notice=recordingDeleteFailed]"));
    }

    /// <summary>
    /// What the debugger did not delete (loaded in another window, being written, files in use) is not dropped silently: a notice bar tells how many,
    /// and those rows stay chosen. One that was already gone counts as deleted.
    /// </summary>
    [Fact]
    public void RecordingsList_ShouldTellHowManyWereNotDeleted()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.RecordingList.Add(Recording("2026-09-09_090000", from: 1, to: 9));
        store.RecordingList.Add(Recording("2026-09-09_100000", from: 10, to: 19));
        store.RecordingList.Add(Recording("2026-09-09_110000", from: 100, to: 300));
        store.DeleteHandler = id => id switch
        {
            "2026-09-09_110000" => RecordingDeleteResult.Opened,
            "2026-09-09_100000" => RecordingDeleteResult.NotFound,
            _ => RecordingDeleteResult.Deleted,
        };
        var cut = Render(context);
        OpenRecordings(cut);
        cut.WaitForAssertion(() => Assert.Equal(1, store.RefreshCount), UnitTimeouts.Hang);
        cut.Find("[data-recording-select-all]").Change(true);

        cut.Find("[data-recording-action=delete]").Click();
        cut.Find("[data-recordings-delete-confirm] [data-confirm-action=confirm]").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, store.RefreshCount), UnitTimeouts.Hang);
        Assert.Equal(3, store.DeleteCalls.Count);
        Assert.StartsWith("1 of 3 recordings could not be deleted", cut.Find("[data-notice=recordingDeleteFailed]").TextContent.Trim(), StringComparison.Ordinal);
        Assert.Equal("true", cut.Find("[data-recording-id='2026-09-09_110000'] [data-recording-select]").GetAttribute("data-recording-select"));
    }

    /// <summary>
    /// The first and the last screen are read after the list is shown, only for Recordings that carry images, and once per Recording
    /// (a saved Recording does not change, so opening the list again does not read the files again).
    /// </summary>
    [Fact]
    public void RecordingsList_ShouldReadThePreviews_OnlyForRecordingsWithImages_AndOnlyOnce()
    {
        using var context = CreateContext(out _, out _, out var store);
        var withImages = Recording("2026-09-09_110000", from: 100, to: 300);
        withImages = withImages with { Runs = [withImages.Runs[0] with { ScreenshotFrames = 2 }] };
        store.RecordingList.Add(Recording("2026-09-09_100000", from: 10, to: 19));
        store.RecordingList.Add(withImages);
        byte[] image = [0xFF, 0xD8, 0xFF, 0xD9];
        store.PreviewSource = _ => new RecordingPreview(
            RecordingRunId,
            new ScreenshotThumbnail(100, DateTimeOffset.UnixEpoch, 4, 4, image),
            new ScreenshotThumbnail(300, DateTimeOffset.UnixEpoch, 4, 4, image),
            OtherRunsWithScreenshots: 0);
        var cut = Render(context);

        OpenRecordings(cut);

        cut.WaitForAssertion(
            () => Assert.Equal(["first", "last"], cut.FindAll("[data-recording-id='2026-09-09_110000'] [data-preview]").Select(preview => preview.GetAttribute("data-preview"))),
            UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-recording-id='2026-09-09_100000'] [data-preview]"));
        Assert.Equal(["2026-09-09_110000"], store.PreviewCalls);

        cut.Find("[data-recording-action='refresh']").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, store.RefreshCount), UnitTimeouts.Hang);
        Assert.Equal(["2026-09-09_110000"], store.PreviewCalls);
        Assert.Equal(2, cut.FindAll("[data-recording-id='2026-09-09_110000'] [data-preview]").Count);
    }

    /// <summary>
    /// Clicking a loaded row enters it without loading again, and the LIVE segment returns to LIVE. Both carry over the place, and the pinned tick too if the run is the same at the destination (ticks of the same run have the same numbers).
    /// The popover closes on entering. The viewed row has data-viewing.
    /// </summary>
    [Fact]
    public void RecordingsList_ViewAndLive_ShouldSwitchTheReadingSource_CarryingThePlaceAndThePinnedTick()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var live = new RunState(RecordingRunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, "live-app", DateTimeOffset.UnixEpoch));
        live.GetOrAddProject(RecordingBuildId, () => new RunProjectState(RecordingBuildId, "App", InstrumentationMapFactory.Map(buildId: RecordingBuildId, files: [InstrumentationMapFactory.File("A.cs")]), ProjectSourceSnapshot.Unknown));
        store.Add(live);
        var recording = Recording("2026-09-09_110000", from: 100, to: 300);
        store.RecordingList.Add(recording);
        store.OpenedRecording = Opened(recording);
        focus.SelectFile(RecordingRunId, RecordingBuildId, fileIndex: 0);
        focus.SeekTo(120);
        var cut = Render(context);
        OpenRecordings(cut);

        cut.Find("[data-recording-row]").Click();

        Assert.Equal((FocusMode.Recording, "2026-09-09_110000", (ulong?)120), (focus.Mode, focus.RecordingId, focus.TickSeq));
        Assert.Equal((RecordingRunId, RecordingBuildId, 0), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex!.Value));
        Assert.Empty(cut.FindAll("[data-recordings=open]"));
        Assert.Empty(store.OpenCalls);

        OpenRecordings(cut);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("true", cut.Find("[data-recording-row]").GetAttribute("data-viewing"));
            },
            UnitTimeouts.Hang);

        cut.Find("[data-toolbar-action=live]").Click();

        Assert.Equal((FocusMode.Live, (ulong?)120, RecordingRunId), (focus.Mode, focus.TickSeq, focus.RunId));
        Assert.Empty(cut.FindAll("[data-recordings=open]"));
    }

    /// <summary>If already LIVE, the LIVE segment only closes the popover without changing the Focus. Close (unloading) does not enter the row, and does not close the popover either.</summary>
    [Fact]
    public void RecordingsList_Live_ShouldOnlyClose_WhenAlreadyLive_AndCloseRow_ShouldKeepTheListOpen()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var recording = Recording("2026-09-09_110000", from: 100, to: 300);
        store.RecordingList.Add(recording);
        store.OpenedRecording = Opened(recording);
        var changes = 0;
        focus.Changed += () => changes++;
        var cut = Render(context);
        OpenRecordings(cut);

        cut.Find("[data-toolbar-action=live]").Click();
        Assert.Empty(cut.FindAll("[data-recordings=open]"));
        Assert.Equal((0, FocusMode.Live), (changes, focus.Mode));

        OpenRecordings(cut);
        cut.Find("[data-recording-action=close]").Click();
        Assert.NotEmpty(cut.FindAll("[data-recordings=open]"));
    }

    /// <summary>Clicking a row not loaded: requests the store, and when the snapshot is placed, moves the Focus to that Recording (the first run if there is no same run + build; the tick is the end = null) and closes the popover. While requesting it has data-pending, and clicking the row does not add another request.</summary>
    [Fact]
    public void RecordingsList_Open_ShouldEnterRecording_WhenTheStoreOpensIt()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var recording = Recording("2026-09-09_110000", from: 100, to: 300);
        store.RecordingList.Add(recording);
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.OpenHandler = id =>
        {
            store.OpenedRecording = Opened(recording);
            return pending.Task;
        };
        var cut = Render(context);
        OpenRecordings(cut);

        cut.Find("[data-recording-row]").Click();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-recording-row]").GetAttribute("data-pending")), UnitTimeouts.Hang);
        Assert.Equal(["2026-09-09_110000"], store.OpenCalls);
        Assert.NotEmpty(cut.FindAll("[data-recordings=open]"));
        cut.Find("[data-recording-row]").Click();
        Assert.Single(store.OpenCalls);
        Assert.NotNull(cut.Find("[data-recording-row] [data-pending-mark]"));

        pending.SetResult(true);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-recordings=open]")), UnitTimeouts.Hang);

        Assert.Equal(FocusMode.Recording, focus.Mode);
        Assert.Equal("2026-09-09_110000", focus.RecordingId);
        Assert.Equal(RecordingRunId, focus.RunId);
        Assert.Null(focus.TickSeq);

        // When opened again, no request mark remains, and there is no notice bar either.
        OpenRecordings(cut);
        Assert.Null(cut.Find("[data-recording-row]").GetAttribute("data-pending"));
        Assert.Empty(cut.FindAll("[data-notice]"));
    }

    /// <summary>The number of loaded Recordings is always visible, and a state-type notice bar is lit while at the limit. A response that could not open at that time gives the limit as the reason.</summary>
    [Fact]
    public void RecordingsList_Usage_ShouldShowTheCount_AndLightTheLimitBand_WhileFull()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.RecordingList.Add(Recording("2026-09-09_110000", from: 100, to: 300));
        store.OpenedRecordingUsage = new OpenedRecordingUsage(3, 4);
        var cut = Render(context);
        OpenRecordings(cut);

        Assert.Equal("3/4", cut.Find("[data-recording-usage]").GetAttribute("data-recording-usage"));
        Assert.Empty(cut.FindAll("[data-notice='recordingLimitReached']"));

        store.OpenedRecordingUsage = new OpenedRecordingUsage(4, 4);
        store.Raise(new ObservationChange(ObservationChangeKind.OpenedRecordingUsageChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='recordingLimitReached']").TextContent), UnitTimeouts.Hang);
        Assert.Equal("4/4", cut.Find("[data-recording-usage]").GetAttribute("data-recording-usage"));

        cut.Find("[data-recording-row]").Click();
        cut.WaitForAssertion(() => Assert.Contains("limit of 4", cut.Find("[data-notice='recordingOpenFailed']").TextContent), UnitTimeouts.Hang);

        // When the number decreases, the notice bar disappears by itself (state type). The local response stays until the next operation.
        store.OpenedRecordingUsage = new OpenedRecordingUsage(2, 4);
        store.Raise(new ObservationChange(ObservationChangeKind.OpenedRecordingUsageChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice='recordingLimitReached']")), UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll("[data-notice='recordingOpenFailed']"));
    }

    /// <summary>Cannot open (absent, broken) is a local notice bar of the toolbar. The Focus does not move, and the popover does not close. It disappears at the next open operation, and also when the list is opened again.</summary>
    [Fact]
    public void RecordingsList_Open_ShouldShowLocalNotice_WhenTheStoreCannotOpenIt()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        store.RecordingList.Add(Recording("2026-09-09_110000", from: 100, to: 300));
        var cut = Render(context);
        OpenRecordings(cut);

        cut.Find("[data-recording-row]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='recordingOpenFailed']").TextContent), UnitTimeouts.Hang);
        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.NotEmpty(cut.FindAll("[data-recordings=open]"));

        cut.Find("[data-recordings-action=close]").Click();
        OpenRecordings(cut);
        Assert.Empty(cut.FindAll("[data-notice]"));

        cut.Find("[data-recording-row]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-notice='recordingOpenFailed']")), UnitTimeouts.Hang);
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.OpenHandler = id =>
        {
            store.OpenedRecording = Opened(Recording(id, 100, 300));
            return pending.Task;
        };
        cut.Find("[data-recording-row]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.NotEmpty(cut.FindAll("[data-recordings=open]"));
                Assert.Empty(cut.FindAll("[data-notice]"));
            },
            UnitTimeouts.Hang);

        pending.SetResult(true);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-recordings=open]")), UnitTimeouts.Hang);
    }

    /// <summary>Close goes to the store (the Seek Policy returns the Focus to LIVE).</summary>
    [Fact]
    public void RecordingsList_Close_ShouldAskTheStore()
    {
        using var context = CreateContext(out _, out _, out var store);
        var recording = Recording("2026-09-09_110000", from: 100, to: 300);
        store.RecordingList.Add(recording);
        store.OpenedRecording = Opened(recording);
        var cut = Render(context);
        OpenRecordings(cut);

        cut.Find("[data-recording-action=close]").Click();

        Assert.Equal(["2026-09-09_110000"], store.CloseCalls);
    }

    /// <summary>Without an output location, there is neither a list nor a refresh (state type; the same single state as the Observation Set list and Freeze). Opening it does not reread.</summary>
    [Fact]
    public void RecordingsList_ShouldExplainUnavailability_WhenRtdRootIsMissing()
    {
        using var context = CreateContext(out _, out _, out var store);
        store.RtdRoot = RtdRootState.Unavailable;
        var cut = Render(context);

        OpenRecordings(cut);

        Assert.Equal("unavailable", cut.Find("[data-pane-content=Recordings]").GetAttribute("data-rtd-root"));
        Assert.NotEmpty(cut.Find("[data-rtd-root-note]").TextContent);
        Assert.True(cut.Find("[data-recording-action=refresh]").HasAttribute("disabled"));
        Assert.Equal(0, store.RefreshCount);
    }

    private static void OpenRecordings(IRenderedComponent<ToolbarPane> cut) => cut.Find("[data-toolbar-action=recordings]").Click();
}
