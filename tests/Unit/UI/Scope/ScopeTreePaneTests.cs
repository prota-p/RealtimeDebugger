using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using Microsoft.AspNetCore.Components.Web;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Scope;

/// <summary>Locks in the Explorer pane with a stub store and the real renderer (bUnit). The rules of the skeleton and rows belong to <c>ScopeTreeProjectionTests</c>.</summary>
public sealed class ScopeTreePaneTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SkippedBuildId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>A project that could not be read in the Recording is shown as a row with a mark, and the mark's title shows why it could not be read. Clicking it does not change the Focus (there is no material to draw).</summary>
    [Fact]
    public void ScopeTreePane_InRecording_ShouldMarkUnreadableProjects_AndIgnoreTheirClicks()
    {
        using var context = CreateContext(out var store, out var focus);
        store.OpenedRecording =OpenedRecording();
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, methodIndex: null, statementId: null, tickSeq: null);

        var cut = context.Render<ScopeTreePane>();

        cut.WaitForAssertion(
            () => Assert.Equal(2, cut.FindAll("[data-scope-kind=project]").Count),
            UnitTimeouts.Hang);
        var unreadable = cut.Find($"[data-scope-kind=project][data-build-id='{SkippedBuildId}']");
        Assert.Equal("true", unreadable.GetAttribute("data-unreadable"));
        Assert.Contains("its files are broken", unreadable.QuerySelector("[data-mark-overlay=problem]")!.GetAttribute("title"));
        Assert.Null(unreadable.GetAttribute("data-expanded"));
        Assert.Null(cut.Find($"[data-scope-kind=project][data-build-id='{BuildId}']").GetAttribute("data-unreadable"));

        unreadable.Click();

        Assert.Null(focus.FileIndex);
        Assert.Equal(BuildId, focus.BuildId);
    }

    /// <summary>Clicking a project row makes the place go only as deep as the project (file and statement are released). Only the arrow opens and closes; clicking the row does not collapse it.</summary>
    [Fact]
    public void ScopeTreePane_ShouldSelectTheProject_WhenItsRowIsClicked_WithoutCollapsing()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        var buildId = run.Projects.Single().BuildId;
        store.Add(run);
        focus.SelectFile(run.RunId, buildId, fileIndex: 0);
        var cut = context.Render<ScopeTreePane>();

        cut.Find(".scope-tree-rows [data-scope-kind=project]").Click();

        Assert.Equal(buildId, focus.BuildId);
        Assert.Null(focus.FileIndex);
        cut.WaitForAssertion(
            () => Assert.Equal("true", cut.Find(".scope-tree-rows [data-scope-kind=project]").GetAttribute("data-selected")),
            UnitTimeouts.Hang);
        Assert.Equal("false", cut.Find("[data-scope-kind=file]").GetAttribute("data-selected"));
        Assert.Equal("true", cut.Find(".scope-tree-rows [data-scope-kind=project]").GetAttribute("data-expanded"));
    }

    /// <summary>Unreadable projects do not occur in live (the reader returns empty).</summary>
    [Fact]
    public void ScopeTreePane_InLive_ShouldNotMarkAnyProjectUnreadable()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        store.Add(run);
        focus.SwitchRun(run.RunId);

        var cut = context.Render<ScopeTreePane>();

        Assert.NotEmpty(cut.FindAll("[data-scope-kind=project]"));
        Assert.Empty(cut.FindAll("[data-unreadable]"));
    }

    /// <summary>The empty state if the Focus has no run (even if there are runs, the Run Follow Policy chooses one, not the Explorer).</summary>
    [Fact]
    public void ScopeTreePane_ShouldShowTheEmptyState_WhenNoRunIsFocused()
    {
        using var context = CreateContext(out var store, out _);
        store.Add(new UiProjectStateBuilder().WithFile("A.cs").Build());

        var cut = context.Render<ScopeTreePane>();

        Assert.Empty(cut.FindAll("[data-explorer-run]"));
        Assert.Empty(cut.FindAll("[data-scope-kind]"));
        Assert.NotEmpty(cut.FindAll(".empty-state"));
    }

    /// <summary>With one run, the heading is the row of the run of the Focus, without the open/close arrow (clicking opens nothing). The tree starts at projects, and has no run row.</summary>
    [Fact]
    public void Header_ShouldShowTheFocusedRun_WithoutToggle_WhenThereIsOneRun()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        store.Add(run);
        focus.SwitchRun(run.RunId);

        var cut = context.Render<ScopeTreePane>();

        var header = cut.Find("[data-explorer-run=focused] [data-scope-kind=run]");
        Assert.Equal(run.RunId.ToString(), header.GetAttribute("data-run-id"));
        Assert.Equal("true", header.GetAttribute("data-run-focused"));
        Assert.Equal("true", header.GetAttribute("data-run-running"));
        Assert.Null(header.GetAttribute("data-expanded"));
        Assert.Empty(cut.FindAll("[data-explorer-run=focused] [data-scope-action=toggle]"));

        header.Click();

        Assert.Empty(cut.FindAll("[data-explorer-run=other]"));
        Assert.Single(cut.FindAll("[data-scope-kind=run]"));
        Assert.Equal(["project", "file"], cut.FindAll(".scope-tree-rows [data-scope-kind]").Select(row => row.GetAttribute("data-scope-kind")));
    }

    /// <summary>With two or more runs, the heading has the open/close arrow. Opening it lists the other runs, and clicking one switches to that run and closes the list. Clicking the heading row opens and closes it too.</summary>
    [Fact]
    public void Header_ShouldOpenTheRunList_AndSwitchToTheChosenRun_ThenClose()
    {
        using var context = CreateContext(out var store, out var focus);
        var (first, second, third) = (
            new UiProjectStateBuilder().WithFile("A.cs").Build(),
            new UiProjectStateBuilder().WithFile("B.cs").Build(),
            new UiProjectStateBuilder().WithFile("C.cs").Build());
        store.Add(first);
        store.Add(second);
        store.Add(third);
        focus.SelectFile(second.RunId, second.Projects.Single().BuildId, fileIndex: 0);

        var cut = context.Render<ScopeTreePane>();
        Assert.Equal("false", cut.Find("[data-explorer-run=focused] [data-scope-kind=run]").GetAttribute("data-expanded"));
        Assert.Empty(cut.FindAll("[data-explorer-run=other]"));

        cut.Find("[data-explorer-run=focused] [data-scope-action=toggle]").Click();

        Assert.Equal("true", cut.Find("[data-explorer-run=focused] [data-scope-kind=run]").GetAttribute("data-expanded"));
        var others = cut.FindAll("[data-explorer-run=other] [data-scope-kind=run]");
        Assert.Equal([first.RunId.ToString(), third.RunId.ToString()], others.Select(row => row.GetAttribute("data-run-id")));
        Assert.All(others, row => Assert.Equal("false", row.GetAttribute("data-run-focused")));

        cut.Find("[data-explorer-run=focused] [data-scope-kind=run]").Click();
        Assert.Empty(cut.FindAll("[data-explorer-run=other]"));
        cut.Find("[data-explorer-run=focused] [data-scope-kind=run]").Click();

        cut.Find($"[data-explorer-run=other] [data-run-id='{third.RunId}']").Click();

        Assert.Equal(third.RunId, focus.RunId);
        Assert.Equal(second.Projects.Single().BuildId, focus.BuildId);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(third.RunId.ToString(), cut.Find("[data-explorer-run=focused] [data-scope-kind=run]").GetAttribute("data-run-id"));
                Assert.Empty(cut.FindAll("[data-explorer-run=other]"));
                Assert.All(cut.FindAll(".scope-tree-rows [data-scope-kind]"), row => Assert.Equal(third.RunId.ToString(), row.GetAttribute("data-run-id")));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>For the heading in a Recording too, whether it is alive is decided not by the run being drawn (only the record has ended) but by the live run with the same run id.</summary>
    [Fact]
    public void Header_InRecording_ShouldTakeLivenessFromTheLiveRun()
    {
        using var context = CreateContext(out var store, out var focus);
        store.OpenedRecording = OpenedRecording();
        store.Add(new RunState(RunId, new RunSummary(4242, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch)));
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, methodIndex: null, statementId: null, tickSeq: null);

        var cut = context.Render<ScopeTreePane>();

        Assert.Equal("true", cut.Find("[data-explorer-run=focused] [data-scope-kind=run]").GetAttribute("data-run-running"));
    }

    /// <summary>
    /// Project and file rows are place targets, and right-click shows the menu of that place at the clicked point (there is no `⋯`). Run rows and unreadable projects are not targets (they have no menu).
    /// In live, the project menu has `Add screenshot…`. During a Recording it is not shown because an intent cannot be requested (going and copying are shown).
    /// </summary>
    [Fact]
    public void PlaceRows_ShouldOpenTheirMenuOnRightClick_ButRunRowsShouldNot()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        store.Add(run);
        focus.SwitchRun(run.RunId);
        var cut = context.Render<ScopeTreePane>();
        var surface = context.Render<OperationSurfacePane>();
        List<string?> Operations() => [.. surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation"))];

        Assert.Null(cut.Find("[data-scope-kind=run]").GetAttribute("data-op-target"));
        Assert.Empty(cut.FindAll("[data-scope-kind] [data-config-action=more]"));
        var project = cut.Find(".scope-tree-rows [data-scope-kind=project]");
        Assert.Equal("project", project.GetAttribute("data-op-target"));
        project.ContextMenu(new MouseEventArgs { ClientX = 30, ClientY = 50 });
        Assert.Contains("left: 30px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(["filterTraceLogHere", "addScreenshot", "copyPath"], Operations());
        surface.Find(".popover-catcher").Click();

        cut.Find("[data-scope-kind=file]").ContextMenu(new MouseEventArgs { ClientX = 40, ClientY = 70 });
        Assert.Equal(["filterTraceLogHere", "copyPath"], Operations());
        surface.Find("[data-operation=copyPath]").Click();
        Assert.Equal("A.cs", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);
    }

    /// <summary>The project menu during a Recording has only going and copying (the request to add a `Screenshot` is not shown). An unreadable project has no menu.</summary>
    [Fact]
    public void PlaceMenu_InRecording_ShouldLeaveOutRequests_AndSkipUnreadableProjects()
    {
        using var context = CreateContext(out var store, out var focus);
        store.OpenedRecording = OpenedRecording();
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, methodIndex: null, statementId: null, tickSeq: null);
        var cut = context.Render<ScopeTreePane>();
        var surface = context.Render<OperationSurfacePane>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-scope-kind=project]").Count), UnitTimeouts.Hang);

        Assert.Null(cut.Find($"[data-scope-kind=project][data-build-id='{SkippedBuildId}']").GetAttribute("data-op-target"));
        cut.Find($"[data-scope-kind=project][data-build-id='{BuildId}']").ContextMenu(new MouseEventArgs { ClientX = 30, ClientY = 50 });

        Assert.Equal(["filterTraceLogHere", "copyPath"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
    }

    /// <summary>If a request from the target dialog opened by `Add screenshot…` in the project menu does not get through, the notice bar at the top of the Explorer that opened the dialog says so.</summary>
    [Fact]
    public void ScreenshotFromTheProjectMenu_ShouldShowItsFailureInTheExplorerBand()
    {
        using var context = CreateContext(out var store, out var focus);
        var requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        requests.ObservationConfigurationHandler = _ => Task.FromException<RealtimeDebugger.Observation.Public.ObservationConfiguration.ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        store.Add(run);
        focus.SwitchRun(run.RunId);
        var cut = context.Render<ScopeTreePane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find(".scope-tree-rows [data-scope-kind=project]").ContextMenu();
        surface.Find("[data-operation=addScreenshot]").Click();
        surface.Find("[data-screenshot-dialog] [data-screenshot-target-option=desktop]").Click();
        surface.Find("[data-screenshot-dialog] [data-screenshot-use]").Click();

        cut.WaitForAssertion(() => Assert.Equal("requestFailed", cut.Find(".scope-tree > [data-notice]").GetAttribute("data-notice")), UnitTimeouts.Hang);
    }

    /// <summary>A Recording with the snapshot of one project, and one project that could not be restored because its files are broken.</summary>
    private static OpenedRecordingState OpenedRecording()
    {
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.MarkTerminated();
        run.GetOrAddProject(
            BuildId,
            () => new RunProjectState(BuildId, "App", InstrumentationMapFactory.Map(buildId: BuildId, projectStableKey: "src/App", files: [InstrumentationMapFactory.File("Worker.cs")]), ProjectSourceSnapshot.Unknown));
        run.ApplyRecordingReadIssues([new RecordingProjectReadIssue(SkippedBuildId, "src/Skipped", RecordingProjectReadStatus.Broken, RecordingMapState.NotBundled, 0)]);

        return new OpenedRecordingState(
            new RecordingSummary(RecordingId, DateTimeOffset.UnixEpoch, null, []),
            [run],
            new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>
            {
                [RunId] = [new RecordingProjectSummary("Skipped", "src/Skipped", SkippedBuildId, 1, 10, BuildSnapshotSource.Complete, BuildSnapshotReason: null)],
            },
            new StubRecordingHistorySource());
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
