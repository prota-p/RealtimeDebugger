using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Projections;

/// <summary>The quick jump candidates (files and methods of all projects of the run), and the order of the fuzzy match with the input.</summary>
public sealed class QuickJumpProjectionTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid WebBuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid AppBuildId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>Candidates are, in the order of project name, each file and its methods (the shortened name; the annotation is the file path).</summary>
    [Fact]
    public void Candidates_ShouldListFilesAndMethods_OfEveryProject_InProjectNameOrder()
    {
        var candidates = QuickJumpProjection.Candidates(Run());

        Assert.Equal(
            [
                (QuickJumpKind.File, "Program.cs", "App"),
                (QuickJumpKind.Method, "Main()", "Program.cs"),
                (QuickJumpKind.File, "Authentication/Providers/Mock/MockProviderSetup.cs", "Web"),
                (QuickJumpKind.Method, "Configure(IServiceCollection)", "Authentication/Providers/Mock/MockProviderSetup.cs"),
                (QuickJumpKind.File, "Authentication/ClaimsTransformation.cs", "Web"),
                (QuickJumpKind.Method, "TransformAsync(ClaimsPrincipal)", "Authentication/ClaimsTransformation.cs"),
            ],
            candidates.Select(candidate => (candidate.Kind, candidate.Label, candidate.Detail)));
        Assert.Equal("Web.Auth.MockProviderSetup.Configure(IServiceCollection)", candidates[3].FullName);
        Assert.Equal((WebBuildId, 0, (int?)0), (candidates[3].BuildId, candidates[3].FileIndex, candidates[3].MethodIndex));
    }

    /// <summary>If the input is empty (whitespace only), shows only files, in the order of the candidates.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Match_ShouldListOnlyFiles_WhenTheQueryIsEmpty(string? query)
    {
        var matches = QuickJumpProjection.Match(QuickJumpProjection.Candidates(Run()), query);

        Assert.Equal(
            ["Program.cs", "Authentication/Providers/Mock/MockProviderSetup.cs", "Authentication/ClaimsTransformation.cs"],
            matches.Select(match => match.Candidate.Label));
        Assert.All(matches, match => Assert.Empty(match.Positions));
    }

    /// <summary>Matches if the characters are contained in order (case and whitespace are ignored). Ways of matching that hit the heads of words and the file name come first.</summary>
    [Fact]
    public void Match_ShouldRankWordStartsInTheFileName_First()
    {
        var matches = QuickJumpProjection.Match(QuickJumpProjection.Candidates(Run()), "mps");

        // The heads M, P, S in the file name MockProviderSetup.cs. Above files matched by characters scattered along the path.
        var first = matches[0];
        Assert.Equal("Authentication/Providers/Mock/MockProviderSetup.cs", first.Candidate.Label);
        Assert.Equal([30, 34, 42], first.Positions);
    }

    /// <summary>A method is matched against its shortened name. Candidates that do not match are not shown.</summary>
    [Fact]
    public void Match_ShouldMatchMethodsByTheirShortName_AndDropTheRest()
    {
        var matches = QuickJumpProjection.Match(QuickJumpProjection.Candidates(Run()), "Trans Async");

        var method = Assert.Single(matches, match => match.Candidate.Kind == QuickJumpKind.Method);
        Assert.Equal("TransformAsync(ClaimsPrincipal)", method.Candidate.Label);
        Assert.Equal([0, 1, 2, 3, 4, 9, 10, 11, 12, 13], method.Positions);
        Assert.DoesNotContain(matches, match => match.Candidate.Label == "Program.cs");
    }

    /// <summary>With the same score, the shorter label comes first (a short name matched consecutively, before the same match inside a long name).</summary>
    [Fact]
    public void Match_ShouldPreferTheShorterLabel_WhenTheScoreTies()
    {
        IReadOnlyList<QuickJumpCandidate> candidates =
        [
            new(QuickJumpKind.File, AppBuildId, 0, null, "Worker/Long.cs", "App", "App/Worker/Long.cs"),
            new(QuickJumpKind.File, AppBuildId, 1, null, "Long.cs", "App", "App/Long.cs"),
        ];

        var matches = QuickJumpProjection.Match(candidates, "long");

        Assert.Equal(["Long.cs", "Worker/Long.cs"], matches.Select(match => match.Candidate.Label));
    }

    /// <summary>Even with the paths of a Map built on Windows (separated by `\`), a match in the file name is above a match in a folder name.</summary>
    [Fact]
    public void Match_ShouldPreferTheFileName_WhenThePathUsesBackslashes()
    {
        IReadOnlyList<QuickJumpCandidate> candidates =
        [
            new(QuickJumpKind.File, AppBuildId, 0, null, @"Util\Calc.cs", "App", @"App/Util\Calc.cs"),
            new(QuickJumpKind.File, AppBuildId, 1, null, @"Calc\Util.cs", "App", @"App/Calc\Util.cs"),
        ];

        var matches = QuickJumpProjection.Match(candidates, "calc");

        Assert.Equal([@"Util\Calc.cs", @"Calc\Util.cs"], matches.Select(match => match.Candidate.Label));
    }

    [Fact]
    public void Segments_ShouldSplitTheLabel_IntoMatchedAndUnmatchedRuns()
    {
        var segments = QuickJumpProjection.Segments("MockProviderSetup.cs", [0, 1, 4, 12]);

        Assert.Equal(
            [("Mo", true), ("ck", false), ("P", true), ("rovider", false), ("S", true), ("etup.cs", false)],
            segments.Select(segment => (segment.Text, segment.IsMatch)));
    }

    /// <summary>The heat of a row is read from the statements under that file or method, at the run's current tick. Cold if there is no project.</summary>
    [Fact]
    public void Row_ShouldReadTheHeatOfTheFileOrMethod()
    {
        var run = Run();
        var matches = QuickJumpProjection.Match(QuickJumpProjection.Candidates(run), "main");
        var row = QuickJumpProjection.Row(0, matches[0], run, isActive: true);

        Assert.Equal((0, "Main()", true), (row.Index, row.Candidate.Label, row.IsActive));
        Assert.Equal(1, row.Heat.TotalStatements);
        Assert.Equal(HeatSummary.Cold, QuickJumpProjection.Row(0, matches[0], run: null, isActive: false).Heat);
    }

    private static RunState Run()
    {
        var run = new RunState(RunId, new RunSummary(1, "Web.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(WebBuildId, () => new RunProjectState(WebBuildId, "Web", WebMap(), ProjectSourceSnapshot.Unknown));
        run.GetOrAddProject(AppBuildId, () => new RunProjectState(AppBuildId, "App", AppMap(), ProjectSourceSnapshot.Unknown));
        return run;
    }

    private static ProjectInstrumentationMap WebMap() =>
        InstrumentationMapFactory.Map(
            buildId: WebBuildId,
            projectName: "Web",
            files:
            [
                InstrumentationMapFactory.File("Authentication/Providers/Mock/MockProviderSetup.cs", [InstrumentationMapFactory.Method("Web.Auth.MockProviderSetup.Configure(IServiceCollection)")]),
                InstrumentationMapFactory.File("Authentication/ClaimsTransformation.cs", [InstrumentationMapFactory.Method("Web.Auth.ClaimsTransformation.TransformAsync(ClaimsPrincipal)", statementId: 1)]),
            ],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0), InstrumentationMapFactory.Statement(fileId: 1, methodId: 0)]);

    private static ProjectInstrumentationMap AppMap() =>
        InstrumentationMapFactory.Map(
            buildId: AppBuildId,
            projectName: "App",
            files: [InstrumentationMapFactory.File("Program.cs", [InstrumentationMapFactory.Method("App.Program.Main()")])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0)]);
}
