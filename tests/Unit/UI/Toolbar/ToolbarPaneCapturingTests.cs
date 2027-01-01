using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Toolbar;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Toolbar.ToolbarPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Toolbar;

/// <summary>
/// The capture mark of the toolbar and the list it opens: a person who has none of the Screenshot panes open still sees that the screen is being captured, and can stop it from there.
/// </summary>
public sealed class ToolbarPaneCapturingTests
{
    private const string Mark = "[data-toolbar-action=capturing]";
    private const string List = "[data-capturing-list]";
    private const string Freeze = "[data-toolbar-action=freeze]";
    private const string ProjectKey = "src/App";
    private static readonly Guid RunA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid RunB = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000002");

    /// <summary>Nothing is shown while nothing is captured: a `Screenshot` that has not found its window, or is minimized, captures nothing.</summary>
    [Theory]
    [InlineData(ScreenshotCoverageState.Unbound)]
    [InlineData(ScreenshotCoverageState.Minimized)]
    [InlineData(ScreenshotCoverageState.Invalid)]
    public void Mark_ShouldNotBeShown_WhileNoRunIsCapturing(ScreenshotCoverageState state)
    {
        using var context = CreateContext(out _, out _, out var store);
        store.Add(Run(RunA, "App.exe", ProjectKey, state));
        store.ObservationConfiguration = StateOf(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process));

        var cut = Render(context);

        Assert.Empty(cut.FindAll(Mark));
    }

    /// <summary>The mark counts the runs of the whole debugger being captured, whichever run has the Focus (here none has it), and goes away when the last capture stops.</summary>
    [Fact]
    public void Mark_ShouldCountCapturingRunsOfTheWholeDebugger_AndDisappearWhenCaptureStops()
    {
        using var context = CreateContext(out _, out _, out var store);
        var first = Run(RunA, "App.exe", ProjectKey, ScreenshotCoverageState.Capturing);
        var second = Run(RunB, "Other.exe", ProjectKey, ScreenshotCoverageState.Capturing);
        store.Add(first);
        store.Add(second);
        store.Add(Run(Guid.NewGuid(), "Idle.exe", ProjectKey, ScreenshotCoverageState.Unbound));
        store.ObservationConfiguration = StateOf(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process));

        var cut = Render(context);

        Assert.Equal(("2", "capturing 2"), (cut.Find(Mark).GetAttribute("data-capturing-runs"), cut.Find(Mark).TextContent.Trim()));

        Stop(store, first);
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find(Mark).GetAttribute("data-capturing-runs")), UnitTimeouts.Hang);

        Stop(store, second);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(Mark)), UnitTimeouts.Hang);
    }

    /// <summary>A click lists what is captured (run, project, target; the window title only in the hover), without moving the Focus.</summary>
    [Fact]
    public void Mark_Click_ShouldListWhatIsCaptured_WithoutMovingTheFocus()
    {
        using var context = CreateContext(out _, out var focus, out var store);
        store.Add(Run(RunA, "App.exe", ProjectKey, ScreenshotCoverageState.Capturing, "Main window"));
        store.ObservationConfiguration = StateOf(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Window, new WindowSelector("Main", "App")));
        var cut = Render(context);
        Assert.Empty(cut.FindAll(List));

        cut.Find(Mark).Click(new MouseEventArgs { ClientX = 300, ClientY = 20 });

        var row = cut.Find($"{List} [data-capturing-run]");
        Assert.Equal((RunA.ToString(), ProjectKey), (row.GetAttribute("data-capturing-run"), row.GetAttribute("data-capturing-project")));
        Assert.Equal("App.exe", row.QuerySelector(".capturing-run")!.TextContent);
        Assert.Equal("window: \"Main\" (App)", row.QuerySelector(".capturing-target")!.TextContent);
        Assert.Equal("Main window", row.QuerySelector(".capturing-target")!.GetAttribute("title"));
        Assert.Null(focus.RunId);
    }

    /// <summary>
    /// `Remove` in a row requests the removal of that project's `Screenshot` (the same request as the menu of the `Screenshot` row; not confirmed).
    /// The list stays until the capture actually stops, and then closes with the mark.
    /// </summary>
    [Fact]
    public void Remove_ShouldRequestRemovingTheScreenshotOfThatProject_AndTheListClosesWhenCaptureStops()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        var run = Run(RunA, "App.exe", ProjectKey, ScreenshotCoverageState.Capturing);
        store.Add(run);
        store.ObservationConfiguration = StateOf(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop));
        var cut = Render(context);
        cut.Find(Mark).Click();

        cut.Find($"{List} [data-capturing-action=remove]").Click();

        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((StubDebuggerRequests.ObservationConfigurationOperation.RemoveScreenshot, ProjectKey), (call.Operation, call.ProjectStableKey));
        }, UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll(List));

        Stop(store, run);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(List)), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll(Mark));
    }

    /// <summary>`Target…` in a row closes the list and opens the dialog for choosing the target of that project's `Screenshot` (starting from its current target). It requests nothing by itself.</summary>
    [Fact]
    public void Target_ShouldOpenTheDialogForThatProject_AndCloseTheList()
    {
        using var context = CreateContext(out var requests, out _, out var store);
        store.Add(Run(RunA, "App.exe", ProjectKey, ScreenshotCoverageState.Capturing));
        var entry = new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop);
        store.ObservationConfiguration = StateOf(entry);
        var operations = context.Services.GetRequiredService<ObjectOperations>();
        var cut = Render(context);
        cut.Find(Mark).Click();

        cut.Find($"{List} [data-capturing-action=target]").Click();

        var dialog = Assert.IsType<ScreenshotSurface>(operations.Surface);
        Assert.Equal((ProjectKey, entry), (dialog.Screenshot.ProjectStableKey, dialog.Existing));
        Assert.Empty(cut.FindAll(List));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    private static RunState Run(Guid runId, string processName, string projectStableKey, ScreenshotCoverageState state, string title = "")
    {
        var run = new RunState(runId, new RunSummary(1, processName, string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        var key = new ScreenshotCoverageKey(runId, projectStableKey);
        run.ApplyScreenshotCoverage(key, new ScreenshotCoverage(key, state, title, 1, DateTimeOffset.UnixEpoch));
        return run;
    }

    // The capture of the run stopped (its `Screenshot` was removed, so the coverage goes away), told to the store's subscribers as the worker's change would be.
    private static void Stop(StubObservationState store, RunState run)
    {
        foreach (var key in run.ScreenshotCoverage.Keys.ToList())
        {
            run.ApplyScreenshotCoverage(key, null);
        }

        store.Raise(new ObservationChange(ObservationChangeKind.ScreenshotCoverageChanged, run.RunId));
    }

    private static ObservationConfigurationState StateOf(params ScreenshotEntry[] screenshots) =>
        ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, ObservationConfigurationTestData.Screenshots(screenshots)));
}
