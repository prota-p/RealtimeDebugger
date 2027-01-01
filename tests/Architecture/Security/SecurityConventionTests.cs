using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;
using static RealtimeDebugger.Tests.Architecture.Security.SecurityRuleAssert;

namespace RealtimeDebugger.Tests.Architecture.Security;

/// <summary>
/// Security protections that are kept by how code is written and where settings are placed (checked across the whole surface. Tests of behavior are held by each layer with the `Threat` Trait).
/// </summary>
/// <remarks>
/// Each stops something that is "kept because there are only 1 or 2 places now" when the places increase. When one is added to an allowlist,
/// humans and AI confirm that the added place satisfies the protection (drawing as text, standard arguments, lock).
/// </remarks>
public partial class SecurityConventionTests
{
    /// <summary>Places allowed to insert HTML. The content is static SVG we wrote (icons), and no outside value gets in.</summary>
    private static readonly string[] HtmlSinkAllowlist = ["src/UI/Components/Shared/IconSprite.razor"];

    /// <summary>Files allowed to start git. The calls are gathered in one function, and the standard arguments are added there.</summary>
    private static readonly string[] GitCallAllowlist =
    [
        "dev/tools/DevCli/Git.cs",
        "tests/Architecture/Governance/Docs/RepositoryFiles.cs",
    ];

    private const string GitStandardArgument = "core.fsmonitor=false";

    private static readonly string[] AuditErrorCodes = ["NU1901", "NU1902", "NU1903", "NU1904"];

    [Fact]
    [Trait("Threat", "value-rendering")]
    public void HtmlSinks_ShouldAppearOnlyInAllowlistedFiles()
    {
        var root = FindRepositoryRoot();
        var source = Path.Combine(root, "src");
        var razorAndCSharp = EnumerateFiles(source, "*.razor").Concat(EnumerateFiles(source, "*.cs")).ToList();
        var scripts = EnumerateFiles(source, "*.js").ToList();
        ScanGuard.EnsureNotEmpty(razorAndCSharp.Count, ".razor / .cs files in src");
        ScanGuard.EnsureNotEmpty(scripts.Count, ".js files in src");

        var violations = FilesMatching(root, razorAndCSharp, RazorHtmlSinkPattern())
            .Concat(FilesMatching(root, scripts, ScriptHtmlSinkPattern()))
            .Except(HtmlSinkAllowlist)
            .ToList();

        AssertNoViolations(violations, ArchitecturePolicies.Security.HtmlSinksAreConfined);
    }

    [Fact]
    public void GitCalls_ShouldAppearOnlyInAllowlistedFiles_WithStandardArguments()
    {
        var root = FindRepositoryRoot();
        // All .cs of the repository (samples, demos and the Unity debuggee too). If folders were named, an added folder would silently be left out.
        // Taken from the git list, which leaves out generated output such as the Library of Unity
        var sources = RepositoryFiles.List(root)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal))
            .Select(path => Path.Combine(root, path))
            .ToList();
        ScanGuard.EnsureNotEmpty(sources.Count, ".cs files in the repository");

        var callers = FilesMatching(root, sources, GitLiteralPattern()).ToList();
        var violations = callers.Except(GitCallAllowlist)
            .Concat(GitCallAllowlist.Where(path => !File.ReadAllText(Path.Combine(root, path)).Contains(GitStandardArgument, StringComparison.Ordinal))
                .Select(path => $"{path} (missing the standard argument {GitStandardArgument})"))
            .ToList();

        // The allowlist points to calls that exist (a rename does not silently take one out of the check)
        Assert.Equal(GitCallAllowlist.Order(StringComparer.Ordinal), callers.Intersect(GitCallAllowlist).Order(StringComparer.Ordinal));
        AssertNoViolations(violations, ArchitecturePolicies.Security.GitCallsUseStandardArguments);
    }

    [Fact]
    public void DependencyPolicy_ShouldLockAndAudit()
    {
        var properties = XDocument.Load(Path.Combine(FindRepositoryRoot(), "DependencyPolicy.props"))
            .Descendants("PropertyGroup").Elements()
            .Where(element => element.Attribute("Condition") == null)
            .ToDictionary(element => element.Name.LocalName, element => element.Value.Trim());

        Assert.Equal("true", properties.GetValueOrDefault("RestorePackagesWithLockFile"));
        Assert.Equal("true", properties.GetValueOrDefault("RestoreLockedMode"));
        Assert.Equal("true", properties.GetValueOrDefault("NuGetAudit"));
        Assert.Equal("all", properties.GetValueOrDefault("NuGetAuditMode"));
        var errors = properties.GetValueOrDefault("WarningsAsErrors", "").Split(';', StringSplitOptions.TrimEntries);
        Assert.All(AuditErrorCodes, code => Assert.Contains(code, errors));
    }

    /// <summary>
    /// The way dependencies are brought in is in effect for all projects of the solution. A project added outside the location of the props is silently left out,
    /// so this reads the result of restore (the settings actually in effect for that project, written in <c>obj/project.assets.json</c>).
    /// </summary>
    [Fact]
    public void EveryProjectInSolution_ShouldBeLockedAndAudited()
    {
        var root = FindRepositoryRoot();
        var projects = XDocument.Load(Directory.EnumerateFiles(root, "*.slnx").Single())
            .Descendants("Project")
            .Select(project => project.Attribute("Path")!.Value.Replace('\\', '/'))
            .ToList();
        ScanGuard.EnsureNotEmpty(projects.Count, "Projects in the solution");

        var violations = projects.SelectMany(project => DependencyViolations(root, project)).ToList();

        AssertNoViolations(violations, ArchitecturePolicies.Security.DependenciesAreLockedAndAudited);
    }

    private static IEnumerable<string> DependencyViolations(string root, string project)
    {
        var directory = Path.GetDirectoryName(Path.Combine(root, project))!;
        if (!File.Exists(Path.Combine(directory, "packages.lock.json")))
        {
            yield return $"{project} (missing packages.lock.json)";
        }

        var assetsPath = Path.Combine(directory, "obj", "project.assets.json");
        Assert.True(File.Exists(assetsPath), $"Not restored (project.assets.json does not exist): {project}");
        using var assets = JsonDocument.Parse(File.ReadAllText(assetsPath));
        var restore = assets.RootElement.GetProperty("project").GetProperty("restore");

        if (!IsTrue(restore, "restoreLockProperties", "restorePackagesWithLockFile") || !IsTrue(restore, "restoreLockProperties", "restoreLockedMode"))
        {
            yield return $"{project} (not fixed by the lock, or a restore that differs from the lock passes)";
        }

        if (!IsTrue(restore, "restoreAuditProperties", "enableAudit") || Text(restore, "restoreAuditProperties", "auditMode") != "all")
        {
            yield return $"{project} (vulnerability advisories are not checked down to transitive dependencies)";
        }

        var errors = restore.TryGetProperty("warningProperties", out var warnings) && warnings.TryGetProperty("warnAsError", out var codes)
            ? codes.EnumerateArray().Select(code => code.GetString()).ToList()
            : [];
        if (AuditErrorCodes.Except(errors).Any())
        {
            yield return $"{project} (the vulnerability advisories NU1901 to NU1904 are not errors)";
        }
    }

    /// <summary>The result of restore writes a boolean as a JSON boolean or a string ("true").</summary>
    private static bool IsTrue(JsonElement restore, string group, string name) =>
        restore.TryGetProperty(group, out var properties) && properties.TryGetProperty(name, out var value) &&
        (value.ValueKind == JsonValueKind.True ||
         (value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

    private static string? Text(JsonElement restore, string group, string name) =>
        restore.TryGetProperty(group, out var properties) && properties.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static IEnumerable<string> FilesMatching(string root, IEnumerable<string> files, Regex pattern) =>
        files.Where(path => pattern.IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'));

    [GeneratedRegex(@"\bMarkupString\b|\bAddMarkupContent\b")]
    private static partial Regex RazorHtmlSinkPattern();

    [GeneratedRegex(@"\binnerHTML\b|\bouterHTML\b|\binsertAdjacentHTML\b|\bdocument\s*\.\s*write")]
    private static partial Regex ScriptHtmlSinkPattern();

    /// <summary>String literal of git as a process name (the very string passed as the argument of the start).</summary>
    [GeneratedRegex("\"git\"")]
    private static partial Regex GitLiteralPattern();
}
