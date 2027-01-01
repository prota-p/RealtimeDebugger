using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;
using RealtimeDebugger.Tests.Architecture.Policies;
using RealtimeDebugger.Tests.Architecture.Support;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

/// <summary>
/// The governance Analyzers are attached to the projects they must be attached to (a missed attachment passes silently, so it is stopped here).
/// </summary>
/// <remarks>
/// Directory.Build.props of <c>src/</c> and <c>tests/</c> attaches them, and makes each attached project pass the mark setting <c>RtdGovernanceAttached</c>
/// to the compiler. The SDK writes it on every build to <c>obj/&lt;configuration&gt;/&lt;TFM&gt;/&lt;name&gt;.GeneratedMSBuildEditorConfig.editorconfig</c>, so
/// the test (which runs after the build) reads it and confirms the result of the conditions of the props.
/// Modules are <see cref="ModuleRoots"/> (those that have a csproj). Not attached to hosts and debuggees.
/// </remarks>
public class GovernanceAttachmentTests
{
    private const string AttachedMark = "build_property.RtdGovernanceAttached = true";

    private static readonly string AnalyzersProjectFileName = $"{typeof(GovernanceRules).Assembly.GetName().Name}.csproj";

    /// <summary>Reads the obj of the same build configuration as the tests.</summary>
    private static readonly string Configuration =
        typeof(GovernanceAttachmentTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";

    [Fact]
    public void GovernanceAnalyzers_ShouldBeAttached_ToEveryModuleAndTestProject()
    {
        var repositoryRoot = FindRepositoryRoot();
        var targets = ModuleRoots.Enumerate(repositoryRoot)
            .SelectMany(module => Directory.EnumerateFiles(module, "*.csproj"))
            .Concat(TestProjects(repositoryRoot).Where(project => !IsDebuggee(repositoryRoot, project)))
            .Where(project => Path.GetFileName(project) != AnalyzersProjectFileName)
            .ToList();

        Assert.NotEmpty(targets);
        Assert.Empty(targets.Where(project => !IsAttached(project)).Select(project => Path.GetRelativePath(repositoryRoot, project)));
    }

    [Fact]
    public void GovernanceAnalyzers_ShouldNotBeAttached_ToHostsAndDebuggees()
    {
        var repositoryRoot = FindRepositoryRoot();
        var excluded = Directory.EnumerateFiles(Path.Combine(repositoryRoot, "src", "Hosts"), "*.csproj", SearchOption.AllDirectories)
            .Concat(TestProjects(repositoryRoot).Where(project => IsDebuggee(repositoryRoot, project)))
            .ToList();

        Assert.NotEmpty(excluded);
        Assert.Empty(excluded.Where(IsAttached).Select(project => Path.GetRelativePath(repositoryRoot, project)));
    }

    /// <summary>The Analyzers project cannot load itself, so the rule that covers all of tests/ is run on its source here.</summary>
    [Fact]
    public async Task AnalyzersProject_ShouldFollowNamespaceRule_WithoutAttachment()
    {
        var folder = Path.Combine(FindRepositoryRoot(), "tests", "Architecture", "Analyzers");
        var sources = EnumerateSourceFiles(folder).Select(path => (File.ReadAllText(path), path)).ToList();

        Assert.NotEmpty(sources);
        var diagnostics = await AnalyzerRunner.RunAsync(new NamespaceFolderAnalyzer(), sources, typeof(GovernanceRules).Assembly.GetName().Name!);
        Assert.Empty(diagnostics.Select(diagnostic => $"{diagnostic.Location.SourceTree?.FilePath}: {AnalyzerRunner.Reason(diagnostic)}"));
    }

    private static IEnumerable<string> TestProjects(string repositoryRoot) =>
        EnumerateFiles(Path.Combine(repositoryRoot, "tests"), "*.csproj");

    private static bool IsDebuggee(string repositoryRoot, string project) =>
        Path.GetRelativePath(repositoryRoot, project)
            .StartsWith(Path.Combine("tests", "Debuggees") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the settings passed to the compiler have the mark of attachment.</summary>
    /// <remarks>
    /// The file name of the settings is the assembly name (= file name of the csproj). Files with a name before a rename or from another output destination can remain in obj,
    /// so this reads the one written last among those of the current configuration and current name.
    /// </remarks>
    private static bool IsAttached(string project)
    {
        var configurationRoot = Path.Combine(Path.GetDirectoryName(project)!, "obj", Configuration);
        var fileName = $"{Path.GetFileNameWithoutExtension(project)}.GeneratedMSBuildEditorConfig.editorconfig";
        var editorConfig = Directory.Exists(configurationRoot)
            ? Directory.EnumerateDirectories(configurationRoot)
                .Select(targetFramework => new FileInfo(Path.Combine(targetFramework, fileName)))
                .Where(file => file.Exists)
                .MaxBy(file => file.LastWriteTimeUtc)
            : null;

        Assert.True(editorConfig is not null, $"Not built (the settings passed to the compiler do not exist): {project}");
        return File.ReadLines(editorConfig.FullName).Any(line => line.Trim() == AttachedMark);
    }
}
