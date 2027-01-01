using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.UI.Components.Recordings;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Recordings;

/// <summary>The Recordings list (a part, unit tests): the data-* of rows, unreadable rows, rows being written, the mark of projects left out, notice bars, and returning operations to the parent. The rules of rows also serve as the tests of the Projection. The processing is in ToolbarPaneRecordingsTests.</summary>
public sealed class RecordingsListViewTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly EnglishUiText UiText = new();

    /// <summary>The rules of the Projection: newer ones first, the length is the union of the ranges of the projects under it, and the user label takes precedence as the label.</summary>
    [Fact]
    public void Projection_ShouldOrderNewestFirst_AndSummarizeRuns()
    {
        var older = Recording("2026-09-09_100000", from: 10, to: 19);
        var newer = new RecordingSummary(
            "2026-09-09_110000",
            DateTimeOffset.UnixEpoch.AddHours(1),
            "note",
            [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, "labeled", [Project("src/App", 100, 200), Project("src/Lib", 150, 300)], [], [])]);

        var rows = RecordingsProjection.Build([older, newer], [], openedRecordingId: null, viewingRecordingId: null);

        Assert.Equal(["2026-09-09_110000", "2026-09-09_100000"], rows.Select(row => row.RecordingId));
        var run = Assert.Single(rows[0].Runs);
        Assert.Equal(("labeled", 201UL), (run.Label, run.TickCount));
        Assert.Equal("App.exe", Assert.Single(rows[1].Runs).Label);
    }

    /// <summary>
    /// A row tells the length of the record in minutes and seconds (the number of ticks moves to the hover), and a Recording whose index does not carry the times
    /// tells the number of ticks as before. The first and the last screen are drawn when read; until then a Recording with images shows only the camera.
    /// </summary>
    [Fact]
    public void Row_ShouldTellTheLengthInRealTime_AndShowTheFirstAndTheLastScreen()
    {
        using var context = new BunitContext();
        RecordingSummary WithRun(string id, TimeSpan? duration, int frames) => new(
            id, DateTimeOffset.UnixEpoch, null,
            [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [Project("src/App", 1, 9)], [], [], frames, duration)]);
        var previews = new Dictionary<string, RecordingPreviewImages> { ["c"] = new("data:first", "data:last", OtherRuns: 1) };
        var rows = RecordingsProjection.Build(
            [WithRun("a", null, 0), WithRun("b", TimeSpan.FromSeconds(84.9), 3), WithRun("c", new TimeSpan(1, 2, 3), 2)],
            [],
            openedRecordingId: null,
            viewingRecordingId: null,
            previews);

        var cut = RenderList(context, rows, parameters => parameters
            .Add(p => p.RunTicksText, UiText.RecordingRunTicks)
            .Add(p => p.PreviewFirstLabel, UiText.RecordingPreviewFirst)
            .Add(p => p.PreviewLastLabel, UiText.RecordingPreviewLast)
            .Add(p => p.HasScreenshotsLabel, UiText.RecordingHasScreenshots)
            .Add(p => p.PreviewOtherRunsText, UiText.RecordingPreviewOtherRuns));

        var byId = cut.FindAll("[data-recording-row]").ToDictionary(row => row.GetAttribute("data-recording-id")!);
        Assert.Equal(
            ["App.exe · 9 ticks", "App.exe · 1:24", "App.exe · 1:02:03"],
            new[] { "a", "b", "c" }.Select(id => byId[id].QuerySelector("[data-run-id]")!.TextContent));
        Assert.Equal([null, "84", "3723"], new[] { "a", "b", "c" }.Select(id => byId[id].QuerySelector("[data-run-id]")!.GetAttribute("data-duration-seconds")));
        Assert.Equal("9 ticks", byId["b"].QuerySelector("[data-run-id]")!.GetAttribute("title"));

        Assert.Equal((null, null), (byId["a"].QuerySelector(".recording-preview")!.GetAttribute("data-recording-screenshots"), byId["a"].QuerySelector(".recording-preview")!.GetAttribute("data-recording-preview")));
        Assert.Empty(byId["a"].QuerySelectorAll("[data-preview], .recording-preview svg"));
        Assert.Equal(("true", null), (byId["b"].QuerySelector(".recording-preview")!.GetAttribute("data-recording-screenshots"), byId["b"].QuerySelector(".recording-preview")!.GetAttribute("data-recording-preview")));
        Assert.Empty(byId["b"].QuerySelectorAll("[data-preview]"));
        Assert.Single(byId["b"].QuerySelectorAll(".recording-preview svg"));
        Assert.Equal(
            [("first", "data:first"), ("last", "data:last")],
            byId["c"].QuerySelectorAll("[data-preview]").Select(image => (image.GetAttribute("data-preview")!, image.GetAttribute("src")!)));
        Assert.All(byId["c"].QuerySelectorAll("[data-preview]"), image => Assert.NotEmpty(image.GetAttribute("alt")!));
        Assert.Equal("+1 run with screenshots", byId["c"].QuerySelector("[data-preview-other-runs]")!.GetAttribute("title"));
    }

    /// <summary>
    /// Recordings whose table of contents cannot be read do not disappear from the list either, but are grouped into one row (the count) below the ones that can be opened. Clicking it opens rows with only the name and the reason (clicking them does not enter. A lamp).
    /// </summary>
    [Fact]
    public void List_ShouldGroupUnreadableRecordings_IntoOneRowThatOpens()
    {
        using var context = new BunitContext();
        var rows = RecordingsProjection.Build(
            [Recording("2026-09-09_110000", from: 100, to: 300)],
            [new UnreadableRecording("2026-09-09_100000", UnreadableRecordingReason.OldFormat), new UnreadableRecording("2026-09-08_100000", UnreadableRecordingReason.Broken)],
            openedRecordingId: null,
            viewingRecordingId: null);
        var entered = new List<string>();

        var cut = RenderList(context, rows, parameters => parameters.Add(p => p.OnEnter, row => entered.Add(row.RecordingId)));

        Assert.Equal(["2026-09-09_110000"], cut.FindAll("[data-recording-row]").Select(row => row.GetAttribute("data-recording-id")));
        var group = cut.Find("[data-recordings-unreadable]");
        Assert.Equal(("closed", "2"), (group.GetAttribute("data-recordings-unreadable"), group.GetAttribute("data-unreadable-count")));
        Assert.Equal("2 recordings can't be opened", group.TextContent.Trim());

        group.Click();

        Assert.Equal("open", cut.Find("[data-recordings-unreadable]").GetAttribute("data-recordings-unreadable"));
        var row = cut.Find("[data-recording-id='2026-09-09_100000']");
        Assert.Equal("oldFormat", row.GetAttribute("data-recording-unreadable"));
        Assert.Contains("older version", row.TextContent);
        Assert.Null(row.GetAttribute("role"));
        Assert.Empty(row.QuerySelectorAll("[data-recording-action]"));
        row.Click();
        Assert.Empty(entered);
    }

    /// <summary>
    /// The projects left out by Freeze are all shown in the row's title (empty ones too), and the mark is added only when some were left out as a loss (too large, other)
    /// (empty = one with no record in the window is not a loss).
    /// </summary>
    [Fact]
    public void Rows_ShouldMarkProjectsLeftOut_ButNotEmptyOnes()
    {
        using var context = new BunitContext();
        var rows = RecordingsProjection.Build(
            [
                WithNotFrozen("2026-09-09_100000", new RecordingNotFrozenProject(Guid.NewGuid(), "Idle", RecordingNotFrozenReason.Empty)),
                WithNotFrozen(
                    "2026-09-09_110000",
                    new RecordingNotFrozenProject(Guid.NewGuid(), "Huge", RecordingNotFrozenReason.TooLarge),
                    new RecordingNotFrozenProject(Guid.NewGuid(), "Idle", RecordingNotFrozenReason.Empty)),
            ],
            [],
            openedRecordingId: null,
            viewingRecordingId: null);

        var cut = RenderList(context, rows);

        var rendered = cut.FindAll("[data-recording-row]");
        Assert.Equal("true", rendered[0].GetAttribute("data-recording-incomplete"));
        Assert.Equal("problem", rendered[0].QuerySelector("[data-recording-badge=incomplete]")!.GetAttribute("data-mark-overlay"));
        var title = rendered[0].QuerySelector(".recording-runs")!.GetAttribute("title")!;
        Assert.Contains("Huge (App.exe): too large to freeze", title);
        Assert.Contains("Idle (App.exe): nothing was recorded", title);
        Assert.Null(rendered[1].GetAttribute("data-recording-incomplete"));
        Assert.Contains("Idle", rendered[1].QuerySelector(".recording-runs")!.GetAttribute("title"));
    }

    /// <summary>
    /// A Recording being written is shown as "being written", not as "unreadable", and cannot be entered yet.
    /// If the list could not be reread, a notice bar says that the list may be out of date (a lamp).
    /// </summary>
    [Fact]
    public void Rows_ShouldSayBeingWritten_AndBandTheStaleList()
    {
        using var context = new BunitContext();
        var rows = RecordingsProjection.Build([], [new UnreadableRecording("2026-09-09_120000", UnreadableRecordingReason.Writing)], openedRecordingId: null, viewingRecordingId: null);

        var cut = RenderList(context, rows, parameters => parameters.Add(p => p.IsListStale, true));

        var row = cut.Find("[data-recording-row]");
        Assert.Equal("true", row.GetAttribute("data-recording-writing"));
        Assert.Null(row.GetAttribute("data-recording-unreadable"));
        Assert.Contains("Being written", row.TextContent);
        Assert.Empty(row.QuerySelectorAll("[data-recording-action]"));
        // It can be opened once written, so it is not put in the group of ones that cannot be opened but shown one by one (not clickable yet).
        Assert.Null(row.GetAttribute("role"));
        Assert.Empty(cut.FindAll("[data-recordings-unreadable]"));
        Assert.Contains("may be out of date", cut.Find("[data-notice=recordingListStale]").TextContent);
    }

    /// <summary>If there is no output location, shows the reason instead of the list, and refresh cannot be clicked. The notice bar shows the given text as is.</summary>
    [Fact]
    public void List_ShouldExplainUnavailability_AndShowTheGivenOpenFailure()
    {
        using var context = new BunitContext();

        var cut = RenderList(context, [], parameters => parameters.Add(p => p.OpenFailedText, "could not open"), isRtdRootAvailable: false);

        Assert.Equal("unavailable", cut.Find("[data-pane-content=Recordings]").GetAttribute("data-rtd-root"));
        Assert.NotEmpty(cut.Find("[data-rtd-root-note]").TextContent);
        Assert.True(cut.Find("[data-recording-action=refresh]").HasAttribute("disabled"));
        Assert.Contains("could not open", cut.Find("[data-notice=recordingOpenFailed]").TextContent);
    }

    /// <summary>
    /// Operations are only returned to the parent (clicking a row or Enter enters it, close comes with the row, refresh is only a signal). Close does not propagate to the row. The time of a row is the text the parent passes.
    /// A row with a request in flight has data-pending and a mark at the left edge, and clicking it returns nothing. data-pending while rereading.
    /// </summary>
    [Fact]
    public void Actions_ShouldBeReturnedToTheParent_AndPendingShouldBeMarked()
    {
        using var context = new BunitContext();
        var rows = new[]
        {
            new RecordingRow("opened", DateTimeOffset.UnixEpoch, null, [], IsOpened: true),
            new RecordingRow("closed", DateTimeOffset.UnixEpoch, null, [], IsOpened: false),
        };
        var calls = new List<string>();

        var cut = RenderList(context, rows, parameters => parameters
            .Add(p => p.PendingRecordingIds, new HashSet<string> { "closed" })
            .Add(p => p.IsRefreshing, false)
            .Add(p => p.FrozenAtText, _ => "00:00:00")
            .Add(p => p.OnEnter, row => calls.Add("enter:" + row.RecordingId))
            .Add(p => p.OnClose, row => calls.Add("close:" + row.RecordingId))
            .Add(p => p.OnRefresh, () => calls.Add("refresh")));

        Assert.Equal("true", cut.Find("[data-recording-id=closed]").GetAttribute("data-pending"));
        Assert.NotNull(cut.Find("[data-recording-id=closed] .recording-time [data-pending-mark]"));
        Assert.Equal("00:00:00", cut.Find("[data-recording-id=opened] .recording-time").TextContent);
        cut.Find("[data-recording-id=closed]").Click();
        cut.Find("[data-recording-id=opened]").Click();
        cut.Find("[data-recording-action=close]").Click();
        cut.Find("[data-recording-action=refresh]").Click();
        Assert.Equal(["enter:opened", "close:opened", "refresh"], calls);

        cut.Render(parameters => parameters.Add(p => p.PendingRecordingIds, new HashSet<string>()).Add(p => p.IsRefreshing, true));
        cut.Find("[data-recording-id=closed]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal("enter:closed", calls[^1]);
        Assert.Equal("true", cut.Find("[data-recording-action=refresh]").GetAttribute("data-pending"));
    }

    private static IRenderedComponent<RecordingsListView> RenderList(
        BunitContext context,
        IReadOnlyList<RecordingRow> rows,
        Action<ComponentParameterCollectionBuilder<RecordingsListView>>? configure = null,
        bool isRtdRootAvailable = true) =>
        context.Render<RecordingsListView>(parameters =>
        {
            parameters
                .Add(p => p.Rows, rows)
                .Add(p => p.IsRtdRootAvailable, isRtdRootAvailable)
                .Add(p => p.Usage, new OpenedRecordingUsage(0, 4))
                .Add(p => p.ListStaleText, UiText.RecordingListStale)
                .Add(p => p.LimitReachedText, UiText.RecordingLimitReached)
                .Add(p => p.UsageText, UiText.RecordingUsage)
                .Add(p => p.RefreshLabel, UiText.RecordingsRefresh)
                .Add(p => p.UnavailableText, UiText.RecordingsUnavailable)
                .Add(p => p.EmptyText, UiText.RecordingsEmpty)
                .Add(p => p.EnterTooltip, UiText.RecordingEnterTooltip)
                .Add(p => p.CloseLabel, UiText.RecordingClose)
                .Add(p => p.RunSummary, UiText.RecordingRunSummary)
                .Add(p => p.UnreadableText, UiText.RecordingUnreadable)
                .Add(p => p.UnreadableGroupText, UiText.RecordingsUnreadableGroup)
                .Add(p => p.NotFrozenTitle, UiText.RecordingNotFrozenTitle);
            configure?.Invoke(parameters);
        });

    private static RecordingSummary WithNotFrozen(string id, params RecordingNotFrozenProject[] notFrozen) =>
        new(id, DateTimeOffset.UnixEpoch, null, [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [Project("src/App", 1, 9)], [], notFrozen)]);

    private static RecordingProjectSummary Project(string key, ulong from, ulong to) => new(key.Split('/')[^1], key, BuildId, from, to, BuildSnapshotSource.Complete, BuildSnapshotReason: null);

    private static RecordingSummary Recording(string id, ulong from, ulong to) =>
        new(id, DateTimeOffset.UnixEpoch, null, [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [Project("src/App", from, to)], [], [])]);
}
