using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>
/// The rules that resolve what is named from outside (a BuildId or ProjectStableKey) to the identity of Execution Facts (run × BuildId). The Control API readers and Inspect share them.
/// The Key is a name, so if the same run has two builds with the same Key, it does not choose and returns the candidates.
/// </summary>
public sealed class ProjectResolutionTests
{
    private const string PluginKey = "src/Plugin";

    private static readonly Guid FirstBuild = Guid.Parse("a1a1a1a1-0000-4000-8000-000000000001");
    private static readonly Guid SecondBuild = Guid.Parse("a2a2a2a2-0000-4000-8000-000000000002");
    private static readonly Guid UnkeyedBuild = Guid.Parse("a3a3a3a3-0000-4000-8000-000000000003");

    [Fact]
    public void Resolve_ShouldFindTheBuild_WhenTheKeyMatchesOneBuild()
    {
        var process = new ObservedProcessBuilder().WithProject(FirstBuild, statementCount: 1, PluginKey).Build();

        var resolution = ProjectResolution.Resolve(process, PluginKey);

        Assert.Equal((ProjectResolutionStatus.Found, FirstBuild), (resolution.Status, resolution.Project?.BuildId));
    }

    [Fact]
    public void Resolve_ShouldReturnTheCandidates_WhenTheKeyMatchesTwoBuilds()
    {
        var process = new ObservedProcessBuilder()
            .WithProject(SecondBuild, statementCount: 1, PluginKey)
            .WithProject(FirstBuild, statementCount: 1, PluginKey)
            .Build();

        var resolution = ProjectResolution.Resolve(process, PluginKey);

        Assert.Equal(ProjectResolutionStatus.Ambiguous, resolution.Status);
        Assert.Null(resolution.Project);
        Assert.Equal([FirstBuild, SecondBuild], resolution.CandidateBuildIds);

        // With a BuildId, each of the builds is determined uniquely.
        Assert.Equal(SecondBuild, ProjectResolution.Resolve(process, SecondBuild.ToString()).Project?.BuildId);
        Assert.Equal(FirstBuild, ProjectResolution.Resolve(process, FirstBuild.ToString("N")).Project?.BuildId);
    }

    [Fact]
    public void Resolve_ShouldReadAnUnkeyedProject_OnlyByItsBuildId()
    {
        var process = new ObservedProcessBuilder().WithProject(UnkeyedBuild, statementCount: 1, projectStableKey: string.Empty).Build();

        Assert.Equal(UnkeyedBuild, ProjectResolution.Resolve(process, UnkeyedBuild.ToString()).Project?.BuildId);
        Assert.Equal(ProjectResolutionStatus.ProjectNotFound, ProjectResolution.Resolve(process, string.Empty).Status);
    }

    [Fact]
    public void Resolve_ShouldTellTheRunAndTheProjectApart_WhenNothingMatches()
    {
        var process = new ObservedProcessBuilder().WithProject(FirstBuild, statementCount: 1, PluginKey).Build();

        Assert.Equal(ProjectResolutionStatus.RunNotFound, ProjectResolution.Resolve(null, PluginKey).Status);
        Assert.Equal(ProjectResolutionStatus.ProjectNotFound, ProjectResolution.Resolve(process, "src/Other").Status);

        // A name in the form of a BuildId that is not in this run is looked up as a Key of the same string (it matches no Key), and is not found.
        Assert.Equal(ProjectResolutionStatus.ProjectNotFound, ProjectResolution.Resolve(process, Guid.NewGuid().ToString()).Status);
    }
}
