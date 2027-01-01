using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// The rule that resolves the place of the Focus in a run (pure functions): as is if the same build is there; otherwise moves only when there is exactly one project with the same name; waits if there is neither.
/// "When it is evaluated and who rewrites the Focus" belongs to <c>FocusPlacePolicyPaneTests</c>.
/// </summary>
public sealed class FocusPlacePolicyTests
{
    /// <summary>If the same build is in the run, the identity stays as is. The names (ProjectStableKey and the relative path separated by `/`) are looked up from the Map.</summary>
    [Fact]
    public void Resolve_ShouldKeepThePlace_AndNameIt_WhenTheBuildIsInTheRun()
    {
        var build = Guid.NewGuid();
        var run = Run(Project(build, "src/App", "A.cs", @"Services\B.cs"));

        Assert.Equal(new FocusPlaceBinding(build, 1, "src/App", "Services/B.cs"), FocusPlacePolicy.Resolve(run, build, 1, null, null));
        Assert.Equal(new FocusPlaceBinding(build, null, "src/App", null), FocusPlacePolicy.Resolve(run, build, null, null, null));
    }

    /// <summary>With the same build, without a file index but with a relative path, looks up the file by the relative path (a place that was waiting from a Focus Link). A relative path that does not exist is dropped.</summary>
    [Fact]
    public void Resolve_ShouldFindTheFileByPath_WhenTheBuildIsInTheRun_AndTheFileIndexIsMissing()
    {
        var build = Guid.NewGuid();
        var run = Run(Project(build, "src/App", "A.cs", @"Services\B.cs"));

        Assert.Equal(new FocusPlaceBinding(build, 1, "src/App", "Services/B.cs"), FocusPlacePolicy.Resolve(run, build, null, "src/App", "Services/B.cs"));
        Assert.Equal(new FocusPlaceBinding(build, null, "src/App", null), FocusPlacePolicy.Resolve(run, build, null, "src/App", "Gone.cs"));
    }

    /// <summary>Drops a file index outside the range of the Map (makes it a place with only the project selected).</summary>
    [Fact]
    public void Resolve_ShouldDropTheFileIndex_WhenItIsOutOfTheMap()
    {
        var build = Guid.NewGuid();
        var run = Run(Project(build, "src/App", "A.cs"));

        Assert.Equal(new FocusPlaceBinding(build, null, "src/App", null), FocusPlacePolicy.Resolve(run, build, 9, null, null));
    }

    /// <summary>If the build is not there, moves to the project with the same name (after a rebuild). The file is looked up by relative path (the index is not used because it belongs to another Map).</summary>
    [Fact]
    public void Resolve_ShouldBindToTheProjectOfTheSameName_AndFindTheFileByPath()
    {
        var rebuilt = Guid.NewGuid();
        var run = Run(Project(rebuilt, "src/App", "B.cs", "A.cs"), Project(Guid.NewGuid(), "src/Library", "A.cs"));

        Assert.Equal(new FocusPlaceBinding(rebuilt, 1, "src/App", "A.cs"), FocusPlacePolicy.Resolve(run, Guid.NewGuid(), 0, "src/App", "A.cs"));
        Assert.Equal(new FocusPlaceBinding(rebuilt, null, "src/App", null), FocusPlacePolicy.Resolve(run, Guid.NewGuid(), 0, "src/App", "Gone.cs"));
        Assert.Equal(new FocusPlaceBinding(rebuilt, null, "src/App", null), FocusPlacePolicy.Resolve(run, buildId: null, null, "src/App", null));
    }

    /// <summary>If neither the build nor a project with the same name is there, waits (null. The Focus is not rewritten).</summary>
    [Fact]
    public void Resolve_ShouldWait_WhenNeitherTheBuildNorTheNameIsInTheRun()
    {
        var run = Run(Project(Guid.NewGuid(), "src/Library", "A.cs"));

        Assert.Null(FocusPlacePolicy.Resolve(run, Guid.NewGuid(), 0, "src/App", "A.cs"));
        Assert.Null(FocusPlacePolicy.Resolve(run, buildId: null, null, null, null));
    }

    /// <summary>A project without a key (outside `.rtd/`) is not regarded as the same project as a keyless project of another build (connects only by BuildId).</summary>
    [Fact]
    public void Resolve_ShouldNotMatchKeylessProjects_ByEmptyKey()
    {
        var keyless = Guid.NewGuid();
        var run = Run(Project(keyless, string.Empty, "A.cs"));

        Assert.Null(FocusPlacePolicy.Resolve(run, Guid.NewGuid(), 0, string.Empty, "A.cs"));
        Assert.Null(FocusPlacePolicy.Resolve(run, Guid.NewGuid(), 0, null, "A.cs"));
        Assert.Equal(new FocusPlaceBinding(keyless, 0, null, "A.cs"), FocusPlacePolicy.Resolve(run, keyless, 0, null, null));
    }

    /// <summary>If the run has two or more builds with the same name, does not move (never guesses when ambiguous).</summary>
    [Fact]
    public void Resolve_ShouldWait_WhenTheNameIsAmbiguous()
    {
        var run = Run(Project(Guid.NewGuid(), "src/App", "A.cs"), Project(Guid.NewGuid(), "src/App", "A.cs"));

        Assert.Null(FocusPlacePolicy.Resolve(run, Guid.NewGuid(), 0, "src/App", "A.cs"));
    }

    /// <summary>
    /// Waiting = the Focus points to a project (a build, or a name without a build) and that project is not in the run. The file index is not looked at.
    /// Not waiting if the project is in the run or nothing is pointed to.
    /// </summary>
    [Fact]
    public void WaitingOf_ShouldTellWhetherTheFocusedProjectIsMissingFromTheRun()
    {
        var build = Guid.NewGuid();
        var run = Run(Project(build, "src/App", "A.cs"));

        Assert.Null(FocusPlacePolicy.WaitingOf(run, build, "src/App", "A.cs"));
        Assert.Null(FocusPlacePolicy.WaitingOf(run, null, null, null));
        Assert.Equal(new FocusPlaceWait("src/Lib", "L.cs"), FocusPlacePolicy.WaitingOf(run, Guid.NewGuid(), "src/Lib", "L.cs"));
        Assert.Equal(new FocusPlaceWait(null, null), FocusPlacePolicy.WaitingOf(run, Guid.NewGuid(), null, null));
        Assert.Equal(new FocusPlaceWait("src/Lib", null), FocusPlacePolicy.WaitingOf(run, null, "src/Lib", null));
        Assert.Equal(new FocusPlaceWait("src/App", "A.cs"), FocusPlacePolicy.WaitingOf(run: null, build, "src/App", "A.cs"));
    }

    private static RunState Run(params RunProjectState[] projects)
    {
        var run = new RunState(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        foreach (var project in projects)
        {
            run.GetOrAddProject(project.BuildId, () => project);
        }

        return run;
    }

    private static RunProjectState Project(Guid buildId, string stableKey, params string[] files) =>
        new(
            buildId,
            "App",
            InstrumentationMapFactory.Map(buildId: buildId, projectStableKey: stableKey, files: [.. files.Select(f => InstrumentationMapFactory.File(f))]),
            ProjectSourceSnapshot.Unknown);
}
