using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// Locks in run following (an invisible pane) with a stub store and the real renderer (bUnit).
/// Runs "notification → return to the renderer → judge → rewrite the Focus" end to end; the rule for regarding runs as the same itself belongs to <c>RunFollowPolicyTests</c>.
/// </summary>
public sealed class RunFollowPolicyPaneTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UnixEpoch;

    /// <summary>Switching changes only the run. The place is not rewritten (if the successor has the same build, it connects as is, down to the statement).</summary>
    [Fact]
    public void Terminated_ShouldSwitchFocus_ToTheOnlySuccessor_KeepingThePlace()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, successor) = (Run("app", T0), Run("app", T0.AddSeconds(5)));
        var build = Guid.NewGuid();
        old.GetOrAddProject(build, () => Project(build, "A.cs", "B.cs"));
        successor.GetOrAddProject(build, () => Project(build, "A.cs", "B.cs"));
        store.Add(old);
        store.Add(successor);
        focus.SelectFile(old.RunId, build, fileIndex: 1);
        focus.SelectStatement(3);
        var cut = context.Render<RunFollowPolicyPane>();

        old.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, old.RunId));

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(successor.RunId, focus.RunId);
                Assert.Equal(build, focus.BuildId);
                Assert.Equal(1, focus.FileIndex);
                Assert.Equal(3, focus.StatementId);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Does not move with zero candidates, several candidates, or a key mismatch (never guesses when ambiguous).</summary>
    [Fact]
    public void Terminated_ShouldNotMove_WhenSuccessorIsAmbiguous()
    {
        using var context = CreateContext(out var store, out var focus);
        var old = Run("app", T0);
        foreach (var run in new[] { old, Run("app", T0.AddSeconds(1)), Run("app", T0.AddSeconds(2)) })
        {
            var build = Guid.NewGuid();
            run.GetOrAddProject(build, () => Project(build, "A.cs"));
            store.Add(run);
        }

        focus.SelectRun(old.RunId, null, null);
        var cut = context.Render<RunFollowPolicyPane>();

        old.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, old.RunId));

        // "Does not move" can only be written as "does not change even after waiting", so read after the rule has run once.
        cut.WaitForAssertion(() => Assert.Equal(old.RunId, focus.RunId), UnitTimeouts.Hang);
        Assert.Equal(old.RunId, focus.RunId);
    }

    /// <summary>Switches as soon as the successor run is registered (projects appear at the first tick, but it does not wait for that).</summary>
    [Fact]
    public void Registered_ShouldFollowAtOnce_WithoutWaitingForProjects()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, successor) = (Run("app", T0), Run("app", T0.AddSeconds(5)));
        store.Add(old);
        store.Add(successor);
        focus.SelectRun(old.RunId, null, null);
        var cut = context.Render<RunFollowPolicyPane>();

        old.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, old.RunId));
        store.Raise(new ObservationChange(ObservationChangeKind.RunRegistered, successor.RunId));

        cut.WaitForAssertion(() => Assert.Equal(successor.RunId, focus.RunId), UnitTimeouts.Hang);
        Assert.Empty(successor.Projects);
    }

    /// <summary>
    /// Switches even if the project of the Focus has not arrived at the successor yet. Only the run changes, and it waits keeping the place (the Focus Place Policy connects it).
    /// </summary>
    [Fact]
    public void Registered_ShouldFollowAtOnce_KeepingThePlace_BeforeTheFocusedProjectArrives()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, successor) = (Run("app", T0), Run("app", T0.AddSeconds(5)));
        var (focused, other) = (Guid.NewGuid(), Guid.NewGuid());
        old.GetOrAddProject(focused, () => Project(focused, "A.cs", "B.cs"));
        old.GetOrAddProject(other, () => Library(other));
        store.Add(old);
        store.Add(successor);
        focus.SelectFile(old.RunId, focused, fileIndex: 1);
        var cut = context.Render<RunFollowPolicyPane>();

        old.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, old.RunId));

        Assert.Empty(successor.Projects);

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(successor.RunId, focus.RunId);
                Assert.Equal(focused, focus.BuildId);
                Assert.Equal(1, focus.FileIndex);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Does not switch while pinned (the Focus is not moved). Switches on returning to the latest.</summary>
    [Fact]
    public void Terminated_ShouldNotMove_WhilePinned_ThenFollowOnceLatest()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, successor) = (Run("app", T0), Run("app", T0.AddSeconds(5)));
        var build = Guid.NewGuid();
        old.GetOrAddProject(build, () => Project(build, "A.cs"));
        successor.GetOrAddProject(build, () => Project(build, "A.cs"));
        store.Add(old);
        store.Add(successor);
        focus.SelectFile(old.RunId, build, fileIndex: 0);
        focus.SeekTo(5);
        var cut = context.Render<RunFollowPolicyPane>();

        old.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, old.RunId));

        // "Does not move" can only be written as "does not change even after waiting", so read after the rule has run once.
        cut.WaitForAssertion(() => Assert.Equal(old.RunId, focus.RunId), UnitTimeouts.Hang);
        Assert.Equal((old.RunId, 5UL), (focus.RunId!.Value, focus.TickSeq!.Value));

        focus.ReturnToLatest();

        cut.WaitForAssertion(() => Assert.Equal(successor.RunId, focus.RunId), UnitTimeouts.Hang);
    }

    [Fact]
    public void Tick_ShouldNotMove_WhileFocusedRunIsStillRunning()
    {
        using var context = CreateContext(out var store, out var focus);
        var (current, other) = (Run("app", T0), Run("app", T0.AddSeconds(5)));
        var build = Guid.NewGuid();
        other.GetOrAddProject(build, () => Project(build, "A.cs"));
        store.Add(current);
        store.Add(other);
        focus.SelectRun(current.RunId, null, null);
        var cut = context.Render<RunFollowPolicyPane>();

        store.Raise(new ObservationChange(ObservationChangeKind.Tick, other.RunId));

        cut.WaitForAssertion(() => Assert.Equal(current.RunId, focus.RunId), UnitTimeouts.Hang);
    }

    /// <summary>If the Focus has no run, chooses one (the first running run). Even a run registered later is chosen if there is still none. Only the run changes.</summary>
    [Fact]
    public void NoFocusedRun_ShouldChooseTheFirstRunningRun_InLive()
    {
        using var context = CreateContext(out var store, out var focus);
        var cut = context.Render<RunFollowPolicyPane>();
        Assert.Null(focus.RunId);

        var (ended, running) = (Run("old", T0), Run("app", T0.AddSeconds(1)));
        ended.MarkTerminated();
        store.Add(ended);
        store.Add(running);
        store.Raise(new ObservationChange(ObservationChangeKind.RunRegistered, running.RunId));

        cut.WaitForAssertion(() => Assert.Equal(running.RunId, focus.RunId), UnitTimeouts.Hang);
        Assert.Null(focus.BuildId);
    }

    /// <summary>In a Recording too, chooses one if the Focus has no run. Whether it is alive is decided by the live run with the same run id; if none is running, the last in order.</summary>
    [Fact]
    public void NoFocusedRun_ShouldChooseFromTheRecording_TakingLivenessFromLive()
    {
        using var context = CreateContext(out var store, out var focus);
        var (gone, alive) = (Run("a", T0), Run("b", T0.AddSeconds(1)));
        gone.MarkTerminated();
        alive.MarkTerminated();
        var live = new RunState(gone.RunId, new RunSummary(1, "App.exe", "DEV-01", "App", "a", T0));
        store.Add(live);
        store.OpenedRecording = new OpenedRecordingState(
            new RecordingSummary("rec", T0, null, []), [gone, alive], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), new StubRecordingHistorySource());
        focus.EnterRecording("rec", runId: null, buildId: null, fileIndex: null, methodIndex: null, statementId: null, tickSeq: null);

        context.Render<RunFollowPolicyPane>().WaitForAssertion(() => Assert.Equal(gone.RunId, focus.RunId), UnitTimeouts.Hang);
        Assert.Equal(FocusMode.Recording, focus.Mode);
    }

    [Fact]
    public void NoRuns_ShouldLeaveTheRunUnselected()
    {
        using var context = CreateContext(out var store, out var focus);
        var cut = context.Render<RunFollowPolicyPane>();

        store.Raise(new ObservationChange(ObservationChangeKind.Tick, Guid.NewGuid()));

        cut.WaitForAssertion(() => Assert.Null(focus.RunId), UnitTimeouts.Hang);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }

    private static RunState Run(string label, DateTimeOffset startedAt) =>
        new(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV-01", "App", label, startedAt));

    private static RunProjectState Library(Guid buildId) =>
        new(buildId, "Library", InstrumentationMapFactory.Map(buildId: buildId, projectStableKey: "library-key", projectName: "Library", files: [InstrumentationMapFactory.File("L.cs")]), ProjectSourceSnapshot.Unknown);

    private static RunProjectState Project(Guid buildId, params string[] files) =>
        new(buildId, "App", InstrumentationMapFactory.Map(buildId: buildId, files: [.. files.Select(f => InstrumentationMapFactory.File(f))]), ProjectSourceSnapshot.Unknown);
}
