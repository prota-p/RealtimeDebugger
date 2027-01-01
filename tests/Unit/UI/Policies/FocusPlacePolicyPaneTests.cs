using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// Locks in the rule for the place of the Focus (an invisible pane) with a stub store and the real renderer (bUnit).
/// Runs "notification → return to the renderer → resolve → rewrite the Focus" end to end; the way of resolving itself belongs to <c>FocusPlacePolicyTests</c>.
/// </summary>
public sealed class FocusPlacePolicyPaneTests
{
    /// <summary>When a place is selected, its names (ProjectStableKey and the relative path) are set on the Focus from the resolved identity. When another place is selected, they are set again.</summary>
    [Fact]
    public void Select_ShouldNameThePlace_FromTheMap()
    {
        using var context = CreateContext(out var store, out var focus);
        var (run, build) = (Run(), Guid.NewGuid());
        run.GetOrAddProject(build, () => Project(build, "src/App", "A.cs", "B.cs"));
        store.Add(run);
        var cut = context.Render<FocusPlacePolicyPane>();

        focus.SelectFile(run.RunId, build, fileIndex: 1);
        cut.WaitForAssertion(() => Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath)), UnitTimeouts.Hang);

        focus.SelectFile(run.RunId, build, fileIndex: 0);
        cut.WaitForAssertion(() => Assert.Equal(("src/App", "A.cs"), (focus.ProjectStableKey, focus.FileRelativePath)), UnitTimeouts.Hang);
    }

    /// <summary>
    /// Restart with the same build: only the run changes, and the Focus waits, keeping its place, until the project arrives. When it arrives, it connects without rewriting anything (the statement stays too).
    /// </summary>
    [Fact]
    public void SwitchRun_ShouldWaitWithThePlace_ThenConnectAsIs_WhenTheSameBuildArrives()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, restarted, build) = (Run(), Run(), Guid.NewGuid());
        old.GetOrAddProject(build, () => Project(build, "src/App", "A.cs", "B.cs"));
        store.Add(old);
        store.Add(restarted);
        var cut = context.Render<FocusPlacePolicyPane>();
        focus.SelectFile(old.RunId, build, fileIndex: 1);
        focus.SelectStatement(3);
        cut.WaitForAssertion(() => Assert.Equal("B.cs", focus.FileRelativePath), UnitTimeouts.Hang);

        focus.SwitchRun(restarted.RunId);
        store.Raise(new ObservationChange(ObservationChangeKind.RunRegistered, restarted.RunId));
        AssertPlace(cut, focus, restarted.RunId, build, fileIndex: 1, statementId: 3);

        restarted.GetOrAddProject(build, () => Project(build, "src/App", "A.cs", "B.cs"));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, restarted.RunId));
        AssertPlace(cut, focus, restarted.RunId, build, fileIndex: 1, statementId: 3);
    }

    /// <summary>
    /// Restart after a rebuild: does not move even if another project arrives first, and when the project with the same name arrives, moves to that build.
    /// The file is looked up by relative path (its index may have changed), and the statement is released (never silently attached to an index of another build).
    /// </summary>
    [Fact]
    public void SwitchRun_ShouldBindByName_WhenTheRebuiltProjectArrives_DroppingTheStatement()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, restarted) = (Run(), Run());
        var (build, rebuilt, library) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        old.GetOrAddProject(build, () => Project(build, "src/App", "A.cs", "B.cs"));
        store.Add(old);
        store.Add(restarted);
        var cut = context.Render<FocusPlacePolicyPane>();
        focus.SelectFile(old.RunId, build, fileIndex: 1);
        focus.SelectStatement(3);
        cut.WaitForAssertion(() => Assert.Equal("B.cs", focus.FileRelativePath), UnitTimeouts.Hang);
        focus.SwitchRun(restarted.RunId);

        restarted.GetOrAddProject(library, () => Project(library, "src/Library", "B.cs"));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, restarted.RunId));
        AssertPlace(cut, focus, restarted.RunId, build, fileIndex: 1, statementId: 3);

        restarted.GetOrAddProject(rebuilt, () => Project(rebuilt, "src/App", "B.cs", "A.cs"));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, restarted.RunId));
        AssertPlace(cut, focus, restarted.RunId, rebuilt, fileIndex: 0, statementId: null);
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));
    }

    /// <summary>
    /// The run changes right after a file of an ended run is selected (run following runs before the names are set): the names are looked up from the Map of a run that has the build,
    /// and the place moves to the rebuilt project. If the destination has no project with the same name, waits with the names.
    /// </summary>
    [Fact]
    public void SwitchRun_RightAfterSelecting_ShouldStillBindByName_FromTheRunThatHasTheBuild()
    {
        using var context = CreateContext(out var store, out var focus);
        var (old, restarted, other) = (Run(), Run(), Run());
        var (build, rebuilt) = (Guid.NewGuid(), Guid.NewGuid());
        old.GetOrAddProject(build, () => Project(build, "src/App", "A.cs", "B.cs"));
        restarted.GetOrAddProject(rebuilt, () => Project(rebuilt, "src/App", "B.cs", "A.cs"));
        store.Add(old);
        store.Add(restarted);
        store.Add(other);
        var cut = context.Render<FocusPlacePolicyPane>();

        // Change the run within the same call, before the invisible pane evaluates.
        cut.InvokeAsync(() =>
        {
            focus.SelectFile(old.RunId, build, fileIndex: 1);
            focus.SwitchRun(restarted.RunId);
        });
        AssertPlace(cut, focus, restarted.RunId, rebuilt, fileIndex: 0, statementId: null);
        Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath));

        cut.InvokeAsync(() =>
        {
            focus.SelectFile(old.RunId, build, fileIndex: 1);
            focus.SwitchRun(other.RunId);
        });
        AssertPlace(cut, focus, other.RunId, build, fileIndex: 1, statementId: null);
        cut.WaitForAssertion(() => Assert.Equal(("src/App", "B.cs"), (focus.ProjectStableKey, focus.FileRelativePath)), UnitTimeouts.Hang);
    }

    /// <summary>There and back: changing to a run without the build of the place does not discard the place, so returning to the original run restores everything down to the statement.</summary>
    [Fact]
    public void SwitchRun_ShouldKeepThePlace_AcrossARunWithoutTheProject_AndBack()
    {
        using var context = CreateContext(out var store, out var focus);
        var (app, other) = (Run(), Run());
        var (build, otherBuild) = (Guid.NewGuid(), Guid.NewGuid());
        app.GetOrAddProject(build, () => Project(build, "src/App", "A.cs", "B.cs"));
        other.GetOrAddProject(otherBuild, () => Project(otherBuild, "src/Other", "X.cs"));
        store.Add(app);
        store.Add(other);
        var cut = context.Render<FocusPlacePolicyPane>();
        focus.SelectFile(app.RunId, build, fileIndex: 1);
        focus.SelectStatement(3);
        cut.WaitForAssertion(() => Assert.Equal("B.cs", focus.FileRelativePath), UnitTimeouts.Hang);

        focus.SwitchRun(other.RunId);
        AssertPlace(cut, focus, other.RunId, build, fileIndex: 1, statementId: 3);

        focus.SwitchRun(app.RunId);
        AssertPlace(cut, focus, app.RunId, build, fileIndex: 1, statementId: 3);
    }

    // "Does not move" can only be written as "does not change even after waiting", so read after the rule has run once.
    private static void AssertPlace(IRenderedComponent<FocusPlacePolicyPane> cut, FocusState focus, Guid runId, Guid buildId, int? fileIndex, int? statementId)
    {
        cut.WaitForAssertion(() => Assert.Equal((runId, buildId, fileIndex, statementId), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex, focus.StatementId)), UnitTimeouts.Hang);
        Assert.Equal((runId, buildId, fileIndex, statementId), (focus.RunId!.Value, focus.BuildId!.Value, focus.FileIndex, focus.StatementId));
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

    private static RunState Run() =>
        new(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV-01", "App", "app", DateTimeOffset.UnixEpoch));

    private static RunProjectState Project(Guid buildId, string stableKey, params string[] files) =>
        new(
            buildId,
            "App",
            InstrumentationMapFactory.Map(buildId: buildId, projectStableKey: stableKey, files: [.. files.Select(f => InstrumentationMapFactory.File(f))]),
            ProjectSourceSnapshot.Unknown);
}
