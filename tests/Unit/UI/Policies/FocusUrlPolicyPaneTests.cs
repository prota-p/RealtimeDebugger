using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.State.Arrangement;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// Locks in the Focus and the URL (an invisible pane) with a stub store, the real renderer (bUnit), and a stub of Blazor's NavigationManager.
/// "The Focus changes → rewrite the URL (history is not stacked)" and "raise the Focus from the URL when the tab starts (drop components that cannot be resolved, and write the resolved form)". The conversion rule itself belongs to <c>FocusUrlPolicyTests</c>.
/// </summary>
public sealed class FocusUrlPolicyPaneTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>Each change of the Focus is copied to the URL, and history is not stacked (replace). The same URL is not written. The tick is not written while viewing the latest.</summary>
    [Fact]
    public void FocusChange_ShouldRewriteTheUrl_WithoutPushingHistory()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        context.Render<FocusUrlPolicyPane>();
        var before = navigation.History.Count;

        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        // The file is written as a relative path. The Focus Place Policy sets the names (here they are set by hand).
        focus.NamePlace("src/App", "B.cs");
        focus.SelectStatement(2);

        Assert.Equal($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=B.cs&statement=2", navigation.Uri);
        Assert.All(navigation.History.Take(navigation.History.Count - before), entry => Assert.True(entry.Options.ReplaceHistoryEntry));

        var count = navigation.History.Count;
        focus.SelectStatement(2);
        Assert.Equal(count, navigation.History.Count);
    }

    /// <summary>
    /// The browser's URL reaches the server late. Even if the Focus moves A → B → A before it arrives, the last one written is A (not skipped even if it looks the same as the old URL).
    /// The same Focus is never written twice in a row.
    /// </summary>
    [Fact]
    public void FocusChange_ShouldWriteTheLastFocus_EvenWhenTheBrowserUrlLagsBehind()
    {
        using var context = new BunitContext();
        var lagging = new LaggingNavigationManager();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<PaneArrangementState>();
        context.Services.AddSingleton<NavigationManager>(lagging);
        var store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        var focus = context.Services.GetRequiredService<FocusState>();
        store.Add(RunWithProject());
        context.Render<FocusUrlPolicyPane>();

        focus.SelectRun(RunId, null, null);
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        focus.SelectRun(RunId, null, null);
        focus.SelectRun(RunId, null, null);

        Assert.Equal([$"http://localhost/?run={RunId}", $"http://localhost/?run={RunId}&build={BuildId}", $"http://localhost/?run={RunId}"], lagging.Written);
    }

    /// <summary>Only remembers the written URLs and does not change its own Uri (the NavigationManager while the notification from the browser has not arrived yet).</summary>
    private sealed class LaggingNavigationManager : NavigationManager
    {
        public LaggingNavigationManager() => Initialize("http://localhost/", "http://localhost/");

        public List<string> Written { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options) => Written.Add(uri);
    }

    /// <summary>
    /// The selected arrangement is copied to the URL too (`arrangement=trace`. Code-centered is not written). The keys of the Focus stay, and the arrangement key stays even when the Focus changes.
    /// At the start, the arrangement of the URL is selected.
    /// </summary>
    [Fact]
    public void Arrangement_ShouldBeReadFromAndWrittenToTheUrl_AlongsideTheFocus()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        var arrangement = context.Services.GetRequiredService<PaneArrangementState>();
        store.Add(RunWithProject());
        navigation.NavigateTo($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&arrangement=trace");

        var cut = context.Render<FocusUrlPolicyPane>();

        Assert.Same(PaneArrangements.Trace, arrangement.Selected);
        cut.WaitForAssertion(() => Assert.Equal(0, focus.FileIndex), UnitTimeouts.Hang);

        focus.SelectStatement(1);
        Assert.Equal($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&statement=1&arrangement=trace", navigation.Uri);

        arrangement.Select(PaneArrangements.Code);
        Assert.Equal($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&statement=1", navigation.Uri);

        arrangement.Select(PaneArrangements.Trace);
        Assert.EndsWith("&statement=1&arrangement=trace", navigation.Uri, StringComparison.Ordinal);
        Assert.True(navigation.History.First().Options.ReplaceHistoryEntry);
    }

    /// <summary>An unknown arrangement value is read as code-centered, and disappears the next time the URL is written.</summary>
    [Fact]
    public void UnknownArrangement_ShouldFallBackToCode_AndLeaveTheUrl()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        var arrangement = context.Services.GetRequiredService<PaneArrangementState>();
        store.Add(RunWithProject());
        navigation.NavigateTo("http://localhost/?arrangement=unknown");

        var cut = context.Render<FocusUrlPolicyPane>();

        Assert.Same(PaneArrangements.Code, arrangement.Selected);
        cut.WaitForAssertion(() => Assert.DoesNotContain("arrangement", navigation.Uri, StringComparison.Ordinal), UnitTimeouts.Hang);
    }

    /// <summary>The Focus is raised from the URL at the start (a place in LIVE). The URL stays as is.</summary>
    [Fact]
    public void Start_ShouldRestoreLiveFocus_FromTheUrl()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        var uri = $"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&method=1&statement=1";
        navigation.NavigateTo(uri);
        var count = navigation.History.Count;

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal(1, focus.StatementId), UnitTimeouts.Hang);
        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Equal((RunId, BuildId, 0, 1), (focus.RunId, focus.BuildId, focus.FileIndex, focus.MethodIndex));
        Assert.Equal(uri, navigation.Uri);
        Assert.Equal(count, navigation.History.Count);
        Assert.Null(focus.LinkMiss);
    }

    /// <summary>If there is a recording, has the store open it, resolves in its snapshot, and goes to Recording mode (with the tick).</summary>
    [Fact]
    public void Start_ShouldOpenTheRecording_AndRestoreRecordingFocus()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.OpenHandler = id =>
        {
            store.OpenedRecording =OpenedRecording();
            return Task.FromResult(true);
        };
        navigation.NavigateTo($"http://localhost/?recording={RecordingId}&run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&tick=150");

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal(FocusMode.Recording, focus.Mode), UnitTimeouts.Hang);
        Assert.Equal([RecordingId], store.OpenCalls);
        Assert.Equal((RecordingId, RunId, BuildId, 0, 150UL), (focus.RecordingId, focus.RunId, focus.BuildId, focus.FileIndex, focus.TickSeq));
    }

    /// <summary>
    /// The tick of a LIVE URL is raised as pinned while its snapshot can be made (the URL stays as is), and stays in the URL even when the place changes while pinned. Returning to the latest removes it from the URL.
    /// </summary>
    [Fact]
    public void Start_ShouldRestoreThePinnedTick_WhenLive_AndKeepItInTheUrlWhilePinned()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        var recorder = new ProjectFlightRecorder(3, new FlightRecorderRetention(RingTicks: 16, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        recorder.Record([1], 5, DateTimeOffset.UnixEpoch);
        store.ActivityTickHistorySource = (_, _, from, to) => recorder.CaptureActivityTickHistory(from, to);
        var uri = $"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&tick=3";
        navigation.NavigateTo(uri);

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal(3UL, focus.TickSeq), UnitTimeouts.Hang);
        Assert.Equal((FocusMode.Live, uri), (focus.Mode, navigation.Uri));
        Assert.Null(focus.LinkMiss);

        focus.SelectStatement(1);
        Assert.Equal($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&statement=1&tick=3", navigation.Uri);

        focus.ReturnToLatest();
        Assert.Equal($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&statement=1", navigation.Uri);
    }

    /// <summary>If the snapshot of the tick of a LIVE URL cannot be made (there is no window), drops only the tick, opens at the latest, rewrites the URL, and tells that "the tick could not be opened".</summary>
    [Fact]
    public void Start_ShouldDropTheTick_WhenLive_AndItsSnapshotCannotBeBuilt()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        navigation.NavigateTo($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&tick=3");

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs", navigation.Uri), UnitTimeouts.Hang);
        Assert.False(focus.IsPinned);
        Assert.Equal((FocusLinkPart.Tick, 0), (focus.LinkMiss!.Part, focus.LinkMiss.OpenedAt.FileIndex));
    }

    /// <summary>If the recording cannot be opened, drops everything and selects nothing in LIVE (the same as a new tab). The URL is rewritten to the resolved form (no query).</summary>
    [Fact]
    public void Start_ShouldDropEverything_WhenTheRecordingCannotBeOpened()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        navigation.NavigateTo($"http://localhost/?recording=missing&run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&tick=150");

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal("http://localhost/", navigation.Uri), UnitTimeouts.Hang);
        Assert.Equal(["missing"], store.OpenCalls);
        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Null(focus.RunId);
        // Never goes to LIVE silently: tells the part that could not be opened (Code says it in a notice bar).
        Assert.Equal(FocusLinkPart.Recording, focus.LinkMiss?.Part);
    }

    /// <summary>
    /// For a build that is not in the read source, waits keeping the build and the names (when it arrives, the Focus Place Policy connects it). The file and statement indexes drop, and the URL is rewritten to the form after dropping.
    /// The pane says that it is waiting, so no notice bar is shown.
    /// </summary>
    [Fact]
    public void Start_ShouldKeepTheBuildAndTheNames_AndDropTheIndexes_WhenTheBuildIsNotThere()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        var gone = Guid.NewGuid();
        navigation.NavigateTo($"http://localhost/?run={RunId}&build={gone}&project=src%2FGone&path=A.cs&statement=1");

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal($"http://localhost/?run={RunId}&build={gone}&project=src%2FGone&path=A.cs", navigation.Uri), UnitTimeouts.Hang);
        Assert.Equal((RunId, gone), (focus.RunId!.Value, focus.BuildId!.Value));
        Assert.Equal(("src/Gone", "A.cs"), (focus.ProjectStableKey, focus.FileRelativePath));
        Assert.Null(focus.FileIndex);
        Assert.Null(focus.StatementId);
        Assert.Null(focus.LinkMiss);
    }

    /// <summary>
    /// <c>set</c> in the URL is not a component of the Focus (the configuration holds the current set). It is treated like an unknown key: even if it is there at the start, no notice bar (something missing in the Focus Link) is shown,
    /// and the place can be opened. <c>set</c> stays, not removed, even when the Focus is written back.
    /// </summary>
    [Fact]
    public void SetInTheUrl_ShouldBeLeftUntouched_WithoutANotice()
    {
        using var context = CreateContext(out var store, out var focus, out var navigation);
        store.Add(RunWithProject());
        navigation.NavigateTo($"http://localhost/?run={RunId}&build={BuildId}&project=src%2FApp&path=A.cs&set=gone");

        var cut = context.Render<FocusUrlPolicyPane>();

        cut.WaitForAssertion(() => Assert.Equal((int?)0, focus.FileIndex), UnitTimeouts.Hang);
        Assert.Null(focus.LinkMiss);
        Assert.Contains("set=gone", navigation.Uri);

        focus.SelectStatement(1);
        cut.WaitForAssertion(() => Assert.Contains("statement=1", navigation.Uri), UnitTimeouts.Hang);
        Assert.Contains("set=gone", navigation.Uri);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus, out BunitNavigationManager navigation)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<PaneArrangementState>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        navigation = (BunitNavigationManager)context.Services.GetRequiredService<NavigationManager>();
        return context;
    }

    /// <summary>A run with 2 methods in file 0 (statements 0 and 1) and 1 method in file 1 (statement 2).</summary>
    private static RunState RunWithProject()
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            files:
            [
                InstrumentationMapFactory.File("A.cs", methods: [InstrumentationMapFactory.Method("M0", 0), InstrumentationMapFactory.Method("M1", 1)]),
                InstrumentationMapFactory.File("B.cs", methods: [InstrumentationMapFactory.Method("N0", 2)]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 2),
                InstrumentationMapFactory.Statement(fileId: 1, methodId: 0),
            ]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        return run;
    }

    private static OpenedRecordingState OpenedRecording()
    {
        var run = RunWithProject();
        run.MarkTerminated();
        var summary = new RecordingSummary(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, 100, 300, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);
        return new OpenedRecordingState(summary, [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), new StubRecordingHistorySource());
    }
}
