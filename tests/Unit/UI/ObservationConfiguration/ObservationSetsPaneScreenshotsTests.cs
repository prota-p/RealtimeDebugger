using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.ObservationConfiguration;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration.ObservationSetsPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>
/// The always-on group (`Always`) of the observation sets pane: judgments come from `Screenshot Coverage`; the entry for adding (the camera in the group heading) and the entries for editing (a click on the item, `Target…` in the menu) both open the dialog for choosing the target (candidate, preview, `Use`); the window list.
/// The dialog is shown by the one host in the window (<c>OperationSurfacePane</c>), so it is rendered alongside and searched.
/// </summary>
public sealed class ObservationSetsPaneScreenshotsTests
{
    private const string Dialog = "[data-screenshot-dialog]";
    private const string Camera = "[data-config-group=always] [data-config-action=addScreenshot]";

    /// <summary>
    /// `Screenshot`s are listed by project Key in the always-on group below the rows (data-config-group="always", the heading is `Always`).
    /// An item has data-config-kind="screenshot", and its judgment comes from `Screenshot Coverage` (it belongs to no set).
    /// </summary>
    [Fact]
    public void ScreenshotItem_ShouldSitInTheAlwaysGroup_AndShowCoverageAsBinding()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().WithScreenshotCoverage(ScreenshotCoverageState.Capturing, "BlazorApp1 - Edge").Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(WindowScreenshot(ProjectKey, "BlazorApp1", "msedge")));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        var group = cut.Find("[data-config-group=always]");
        Assert.Equal(("1", "Always"), (group.GetAttribute("data-screenshot-count"), group.QuerySelector(".configuration-group-label")!.TextContent));
        var item = cut.Find($"[data-config-group=always] [data-config-row]{ScreenItem}");
        Assert.Equal("screenshot", item.GetAttribute("data-config-kind"));
        Assert.False(item.HasAttribute("data-set-id"));
        Assert.Equal("bound", item.GetAttribute("data-binding"));
        Assert.Equal("0", cut.Find("[data-pane-content=ObservationSets]").GetAttribute("data-row-count"));
        // It does not point to a statement, so data-stmt-id is not exposed (never let 0 read as "statement 0")
        Assert.False(item.HasAttribute("data-stmt-id"));
        Assert.Contains("window: \"BlazorApp1\" (msedge)", item.TextContent);
        Assert.Contains("BlazorApp1 - Edge", item.TextContent);
        Assert.Equal("window", item.GetAttribute("data-screenshot-target"));
        // A `Screenshot` is not matched to a build, so its hover says whether it is captured.
        Assert.Equal("capturing", item.QuerySelector(".state-overlay")!.GetAttribute("title"));
    }

    /// <summary>When the Screenshot Coverage changes, the judgment of the item changes too (as with `Held`, an event replaces the copy).</summary>
    [Fact]
    public void ScreenshotItem_ShouldFollowCoverageChanges()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().WithScreenshotCoverage(ScreenshotCoverageState.Capturing, "WinFormsApp1").Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        Assert.Equal("bound", cut.Find(ScreenItem).GetAttribute("data-binding"));

        var key = new ScreenshotCoverageKey(run.RunId, ProjectKey);
        run.ApplyScreenshotCoverage(key, new ScreenshotCoverage(key, ScreenshotCoverageState.Unbound, string.Empty, 1, DateTimeOffset.UnixEpoch));
        store.Raise(new ObservationChange(ObservationChangeKind.ScreenshotCoverageChanged, run.RunId));

        cut.WaitForAssertion(() => Assert.Equal("unbound", cut.Find(ScreenItem).GetAttribute("data-binding")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// A click on the row opens the dialog with the current target as the candidate, and captures it at once for the preview (a mark on the window matching the current selector). A click on a row of the window list changes the candidate and captures again, but
    /// makes no request. `Use` does a Put to the same project with the full title and the process name (the note and size are carried over), and acceptance closes the dialog. The destination is the project (outside the sets).
    /// </summary>
    [Fact]
    public void EditScreenshot_ShouldPreviewTheCandidate_AndPutItOnUse_KeepingNoteAndLongEdge()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        requests.Windows.Add(new TopLevelWindow("BlazorApp1 - Edge", "msedge", 42));
        requests.Windows.Add(new TopLevelWindow("Terminal", "WindowsTerminal", 7));
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Window, new WindowSelector("BlazorApp1", "msedge"), "the browser", 640)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        Assert.Empty(surface.FindAll(Dialog));

        cut.Find(ScreenItem).Click();

        Assert.Equal("true", surface.Find($"{Dialog} [data-screenshot-target-option=window]").GetAttribute("data-selected"));
        Assert.Equal("BlazorApp1", surface.Find($"{Dialog} [data-screenshot-window-input]").GetAttribute("value"));
        Assert.Equal("true", surface.Find($"{Dialog} [data-screenshot-window-choice='BlazorApp1 - Edge']").GetAttribute("data-current"));
        // The current target is captured on opening
        var opened = Assert.Single(requests.PreviewCalls);
        Assert.Equal((ScreenshotTargetKind.Window, "BlazorApp1", "msedge"), (opened.Kind, opened.Window!.TitleContains, opened.Window.ProcessName));
        Assert.Equal("captured", surface.Find($"{Dialog} [data-screenshot-preview]").GetAttribute("data-screenshot-preview"));
        Assert.NotNull(surface.Find($"{Dialog} [data-screenshot-preview] img"));
        // The list is filtered by the title fragment, so windows that do not match are not shown
        Assert.Empty(surface.FindAll($"{Dialog} [data-screenshot-window-choice='Terminal']"));

        surface.Find($"{Dialog} [data-screenshot-window-input]").Input(string.Empty);
        surface.Find($"{Dialog} [data-screenshot-window-choice='Terminal']").Click();

        Assert.Equal("true", surface.Find($"{Dialog} [data-screenshot-window-choice='Terminal']").GetAttribute("data-selected"));
        Assert.Equal(("Terminal", "WindowsTerminal"), (requests.PreviewCalls[^1].Window!.TitleContains, requests.PreviewCalls[^1].Window!.ProcessName));
        Assert.Empty(requests.ObservationConfigurationCalls);

        surface.Find($"{Dialog} [data-screenshot-use]").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal(ObservationConfigurationOperation.PutScreenshot, call.Operation);
            var entry = call.Screenshot!;
            Assert.Equal((ProjectKey, ScreenshotTargetKind.Window, "Terminal", "WindowsTerminal", "the browser", (int?)640),
                (entry.ProjectStableKey, entry.Target, entry.Window!.TitleContains, entry.Window.ProcessName, entry.Note, entry.LongEdge));
        }, UnitTimeouts.Hang);
        cut.WaitForAssertion(() => Assert.Empty(surface.FindAll(Dialog)), UnitTimeouts.Hang);
    }

    /// <summary>
    /// A click on a kind makes it the candidate and captures it, but only `Use` makes a request. `window` has no candidate until a window or title fragment is chosen (`Use` is not clickable. An empty Enter does not make a candidate either),
    /// and Enter makes the typed fragment the candidate (the current process name is carried over). `Use` with the same target as now closes without a request. Esc closes without a request.
    /// </summary>
    [Fact]
    public void ScreenshotDialog_ShouldMakeCandidates_AndRequestOnlyOnUse()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        const string Use = $"{Dialog} [data-screenshot-use]";

        // The same target = closes without a request. process captures the process of the focused run
        cut.Find(ScreenItem).Click();
        Assert.Equal((ScreenshotTargetKind.Process, 1234), (requests.PreviewCalls[^1].Kind, requests.PreviewCalls[^1].ProcessId));
        surface.Find(Use).Click();
        Assert.Empty(surface.FindAll(Dialog));

        // window: no candidate when only chosen or with an empty Enter. Esc closes
        cut.Find(ScreenItem).Click();
        surface.Find($"{Dialog} [data-screenshot-target-option=window]").Click();
        Assert.True(surface.Find(Use).HasAttribute("disabled"));
        Assert.Equal("none", surface.Find($"{Dialog} [data-screenshot-preview]").GetAttribute("data-screenshot-preview"));
        surface.Find($"{Dialog} [data-screenshot-window-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.True(surface.Find(Use).HasAttribute("disabled"));
        surface.Find($"{Dialog} [data-screenshot-window-input]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.WaitForAssertion(() => Assert.Empty(surface.FindAll(Dialog)), UnitTimeouts.Hang);

        cut.Find(ScreenItem).Click();
        surface.Find($"{Dialog} [data-screenshot-target-option=window]").Click();
        surface.Find($"{Dialog} [data-screenshot-window-input]").Input("Terminal");
        surface.Find($"{Dialog} [data-screenshot-window-input]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal("Terminal", requests.PreviewCalls[^1].Window!.TitleContains);
        Assert.Empty(requests.ObservationConfigurationCalls);
        surface.Find(Use).Click();
        cut.WaitForAssertion(() =>
        {
            var entry = Assert.Single(requests.ObservationConfigurationCalls).Screenshot!;
            Assert.Equal((ScreenshotTargetKind.Window, "Terminal", (string?)null), (entry.Target, entry.Window!.TitleContains, entry.Window.ProcessName));
        }, UnitTimeouts.Hang);

        cut.WaitForAssertion(() => Assert.Empty(surface.FindAll(Dialog)), UnitTimeouts.Hang);
        cut.Find(ScreenItem).Click();
        surface.Find($"{Dialog} [data-screenshot-target-option=desktop]").Click();
        Assert.Equal(ScreenshotTargetKind.Desktop, requests.PreviewCalls[^1].Kind);
        Assert.Single(requests.ObservationConfigurationCalls);
        surface.Find(Use).Click();
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, requests.ObservationConfigurationCalls.Count);
            var entry = requests.ObservationConfigurationCalls[1].Screenshot!;
            Assert.Equal(ScreenshotTargetKind.Desktop, entry.Target);
            Assert.Null(entry.Window);
        }, UnitTimeouts.Hang);
    }

    /// <summary>When the candidate is changed repeatedly, only the picture of the last candidate is shown (earlier pictures arriving late are discarded). A pending mark is shown while capturing.</summary>
    [Fact]
    public void ScreenshotDialog_ShouldShowOnlyTheLatestCandidatesPreview()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var pending = new Dictionary<ScreenshotTargetKind, TaskCompletionSource<ScreenshotPreview>>();
        requests.Preview = target =>
        {
            var source = new TaskCompletionSource<ScreenshotPreview>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[target.Kind] = source;
            return source.Task;
        };
        var run = Run().Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{Camera}").Click();
        Assert.Equal("pending", surface.Find($"{Dialog} [data-screenshot-preview]").GetAttribute("data-screenshot-preview"));
        surface.Find($"{Dialog} [data-screenshot-target-option=desktop]").Click();

        cut.InvokeAsync(() => pending[ScreenshotTargetKind.Desktop].SetResult(new ScreenshotPreview(ScreenshotPreviewStatus.Captured, "Primary monitor", 1, 1, new byte[] { 1 })));
        cut.WaitForAssertion(() => Assert.Equal("Primary monitor", surface.Find($"{Dialog} [data-screenshot-preview-title]").TextContent), UnitTimeouts.Hang);
        cut.InvokeAsync(() => pending[ScreenshotTargetKind.Process].TrySetResult(ScreenshotPreview.Failed(ScreenshotPreviewStatus.NoWindow)));

        cut.WaitForAssertion(() => Assert.Equal("captured", surface.Find($"{Dialog} [data-screenshot-preview]").GetAttribute("data-screenshot-preview")), UnitTimeouts.Hang);
        Assert.Equal("Primary monitor", surface.Find($"{Dialog} [data-screenshot-preview-title]").TextContent);
    }

    /// <summary>When it cannot be captured, the reason is shown. For `process`, if the focused run does not have the project, nothing is captured and it is "nothing to capture".</summary>
    [Fact]
    public void ScreenshotDialog_ShouldSayWhyThereIsNoPreview()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        requests.Preview = _ => Task.FromResult(ScreenshotPreview.Failed(ScreenshotPreviewStatus.Minimized, "BlazorApp1"));
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry("src/Other", ScreenshotTargetKind.Process),
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-screenshot-project='src/Other']").Click();
        Assert.Equal("noProcess", surface.Find($"{Dialog} [data-screenshot-preview]").GetAttribute("data-screenshot-preview"));
        Assert.Empty(requests.PreviewCalls);
        // Not being able to capture only means there is no help for deciding; it does not prevent deciding
        Assert.False(surface.Find($"{Dialog} [data-screenshot-use]").HasAttribute("disabled"));
        surface.Find(Dialog).Click();

        cut.Find(ScreenItem).Click();
        Assert.Equal("minimized", surface.Find($"{Dialog} [data-screenshot-preview]").GetAttribute("data-screenshot-preview"));
        Assert.Equal("BlazorApp1", surface.Find($"{Dialog} [data-screenshot-preview-title]").TextContent);
    }

    /// <summary>
    /// The camera in the heading of the always-on group adds a `Screenshot` (the target is the focused project of the focused run. The destination is the project, outside the sets).
    /// A click opens the dialog (tells which project is captured. The candidate is `process`), and `Use` adds it. A click on the backdrop cancels.
    /// Without a focused project, it is not clickable and the hover tells the reason. If the project already has one, it opens the dialog for editing with the current target.
    /// </summary>
    [Fact]
    public void AddScreenshot_ShouldGoToTheFocusedProject_AndEditItWhenItExists()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Default(), ObservationSet.Empty("probe")], "probe"));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        // Not clickable without a focused project
        Assert.True(cut.Find(Camera).HasAttribute("disabled"));
        Assert.StartsWith("Select a file", cut.Find(Camera).GetAttribute("title"));

        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        cut.WaitForAssertion(() => Assert.False(cut.Find(Camera).HasAttribute("disabled")), UnitTimeouts.Hang);

        // The dialog opens, and the line at the top tells the destination (project). It does not tell which set (outside the sets). A click on the backdrop cancels.
        cut.Find(Camera).Click();
        Assert.Equal($"Capture {ProjectKey}", surface.Find($"{Dialog} [data-screenshot-dialog-heading]").TextContent.Trim());
        Assert.Equal("true", surface.Find($"{Dialog} [data-screenshot-target-option=process]").GetAttribute("data-selected"));
        surface.Find(Dialog).Click();
        Assert.Empty(surface.FindAll(Dialog));
        Assert.Empty(requests.ObservationConfigurationCalls);

        cut.Find(Camera).Click();
        surface.Find($"{Dialog} [data-screenshot-target-option=desktop]").Click();
        Assert.Empty(requests.ObservationConfigurationCalls);
        surface.Find($"{Dialog} [data-screenshot-use]").Click();
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.PutScreenshot, ProjectKey), (call.Operation, call.ProjectStableKey));
            Assert.Equal((ProjectKey, ScreenshotTargetKind.Desktop), (call.Screenshot!.ProjectStableKey, call.Screenshot.Target));
        }, UnitTimeouts.Hang);
        // It was accepted, so the dialog closes.
        cut.WaitForAssertion(() => Assert.Empty(surface.FindAll(Dialog)), UnitTimeouts.Hang);

        // If the project already has one, the camera is the entry for editing (the dialog filled with the current target).
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Default(), ObservationSet.Empty("probe")], "probe", [new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop)]));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(() => Assert.StartsWith("Edit", cut.Find(Camera).GetAttribute("title")), UnitTimeouts.Hang);
        Assert.False(cut.Find(Camera).HasAttribute("disabled"));
        cut.Find(Camera).Click();
        Assert.Equal("true", surface.Find($"{Dialog} [data-screenshot-target-option=desktop]").GetAttribute("data-selected"));
    }

    /// <summary>
    /// `⋯` of an always-on item and right-click open the menu of the `Screenshot` (`Target…`, `Remove`) at the clicked point. The row has no delete button.
    /// `Remove` makes the request without confirmation (there is one per project, and it can be put back at once from the camera. The destination is the project), and `Target…` opens the same dialog as a click on the row.
    /// </summary>
    [Fact]
    public void ScreenshotMenu_ShouldOpenFromMoreAndRightClick_AndRemoveWithoutConfirmation()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop) with { Note = "the app" }));
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        Assert.Empty(cut.FindAll($"{ScreenItem} [data-config-action=remove]"));
        Assert.Equal("screenshot", cut.Find(ScreenItem).GetAttribute("data-op-target"));

        cut.Find(ScreenItem).ContextMenu(new MouseEventArgs { ClientX = 60, ClientY = 300 });
        Assert.Contains("left: 60px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(["screenshotTarget", "removeScreenshot"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=screenshotTarget]").Click();
        Assert.Equal("true", surface.Find($"{Dialog} [data-screenshot-target-option=desktop]").GetAttribute("data-selected"));
        surface.Find(Dialog).Click();
        Assert.Empty(surface.FindAll(Dialog));

        cut.Find($"{ScreenItem} [data-config-action=more]").Click();
        surface.Find("[data-operation=removeScreenshot]").Click();

        Assert.Empty(surface.FindAll("[data-operation-confirm]"));
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.RemoveScreenshot, ProjectKey), (call.Operation, call.ProjectStableKey));
        }, UnitTimeouts.Hang);
    }

    /// <summary>A double-click on a row of the window list decides on that window (the full title and the process name). Even if another project has a `Screenshot`, the destination for adding is the focused project.</summary>
    [Fact]
    public void AddScreenshot_ShouldUseAWindowOnDoubleClick()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        requests.Windows.Add(new TopLevelWindow("Terminal", "WindowsTerminal", 7));
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry("src/Other", ScreenshotTargetKind.Process)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find($"{Camera}").Click();
        surface.Find($"{Dialog} [data-screenshot-target-option=window]").Click();
        surface.Find($"{Dialog} [data-screenshot-window-choice='Terminal']").DoubleClick();

        cut.WaitForAssertion(() =>
        {
            var entry = Assert.Single(requests.ObservationConfigurationCalls).Screenshot!;
            Assert.Equal((ProjectKey, ScreenshotTargetKind.Window, "Terminal", "WindowsTerminal"), (entry.ProjectStableKey, entry.Target, entry.Window!.TitleContains, entry.Window.ProcessName));
        }, UnitTimeouts.Hang);
    }

    /// <summary>For a `Screenshot` of a project not in the focused run, the camera mark is dimmed, and in addition text says "not in this run" (looking at Screen does not tell the reason).</summary>
    [Fact]
    public void ScreenshotItem_ShouldSayNotInThisRun_WhenTheProjectIsNotInTheFocusedRun()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry("src/Other", ScreenshotTargetKind.Process)));
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();

        var item = cut.Find("[data-screenshot-project='src/Other']");
        Assert.Equal("notInRun", item.GetAttribute("data-binding"));
        Assert.Equal("notInRun", item.GetAttribute("data-judgement"));
        var camera = item.QuerySelector("[data-mark-dim]")!;
        Assert.Equal(("true", null), (camera.GetAttribute("data-mark-dim"), camera.GetAttribute("data-mark-overlay")));
        Assert.StartsWith("not in this run", camera.GetAttribute("title"));
        Assert.Equal("not in this run", item.QuerySelector("[data-not-in-run]")!.TextContent);
    }

    /// <summary>The window list is not fetched on every render (it is a query to the OS and changes independently of the flow of facts). It is reread every time the dialog opens.</summary>
    [Fact]
    public void WindowList_ShouldBeFetchedOnlyWhenTheDialogOpens()
    {
        using var context = CreateContext(out var requests, out var focus, out var store);
        var run = Run().Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<ObservationSetsPane>();
        var surface = context.Render<OperationSurfacePane>();
        Assert.Equal(0, requests.ListWindowsCount);

        store.Raise(new ObservationChange(ObservationChangeKind.Tick, run.RunId));
        cut.WaitForAssertion(() => Assert.Equal(0, requests.ListWindowsCount), UnitTimeouts.Hang);

        requests.Windows.Add(new TopLevelWindow("WinFormsApp1", "WinFormsApp1", 7));
        cut.Find($"{Camera}").Click();
        surface.Find($"{Dialog} [data-screenshot-target-option=window]").Click();
        Assert.Equal("1", surface.Find($"{Dialog} [data-window-count]").GetAttribute("data-window-count"));
        Assert.Equal(1, requests.ListWindowsCount);
    }
}
