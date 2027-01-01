using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Governance.Core.SourceScan;
using static RealtimeDebugger.Tests.Architecture.Security.SecurityRuleAssert;

namespace RealtimeDebugger.Tests.Architecture.Security;

/// <summary>The keys of the threat model and the `Threat` Traits of the tests match.</summary>
public partial class SecurityConventionThreatKeysTests
{
    private const string ThreatModelPath = "docs/ja/security/threat-model.md";

    /// <summary>The state that claims a defense. A key in this state without a test is a claim nothing holds in place.</summary>
    private const string DefendedMark = "✅";

    /// <summary>Defended keys whose defense is not behavior of the product, so no test can pin it. The value is the reason.</summary>
    private static readonly Dictionary<string, string> ThreatKeysWithoutTests = new(StringComparer.Ordinal)
    {
        ["ai-reads-values"] = "The defense is the wording of the guides handed to an AI; the debugger itself does nothing to the values",
    };

    /// <summary>
    /// The threat model and the tests point at each other only through the key string, and nothing else reads it:
    /// a misspelled Trait, a renamed key or a defended row that lost its tests would otherwise go unnoticed.
    /// </summary>
    [Fact]
    public void ThreatKeys_ShouldMatchBetweenThreatModelAndTests()
    {
        var root = FindRepositoryRoot();
        var states = ThreatStates(File.ReadAllLines(Path.Combine(root, ThreatModelPath)));
        ScanGuard.EnsureNotEmpty(states.Count, $"Threat keys in the table of {ThreatModelPath}");

        var tests = EnumerateSourceFiles(Path.Combine(root, "tests")).ToList();
        ScanGuard.EnsureNotEmpty(tests.Count, ".cs files in tests");
        var marked = tests
            .SelectMany(path => ThreatTraitPattern().Matches(File.ReadAllText(path))
                .Select(match => (Key: match.Groups["key"].Value, File: Path.GetRelativePath(root, path).Replace('\\', '/'))))
            .ToLookup(trait => trait.Key, trait => trait.File, StringComparer.Ordinal);
        ScanGuard.EnsureNotEmpty(marked.Count, "Threat Traits in tests");

        var unknown = marked
            .Where(group => !states.ContainsKey(group.Key))
            .SelectMany(group => group.Distinct().Select(file => $"{file} (the Trait \"{group.Key}\" is not a key in the table)"));
        var untested = states
            .Where(row => row.Value.StartsWith(DefendedMark, StringComparison.Ordinal) && !marked.Contains(row.Key) && !ThreatKeysWithoutTests.ContainsKey(row.Key))
            .Select(row => $"{ThreatModelPath} (the key `{row.Key}` is {DefendedMark} but no test carries its Trait)");
        var staleExceptions = ThreatKeysWithoutTests.Keys
            .Where(key => !states.ContainsKey(key) || marked.Contains(key))
            .Select(key => $"exception \"{key}\" (the key is gone from the table, or a test now carries its Trait)");

        AssertNoViolations([.. unknown, .. untested, .. staleExceptions], ArchitecturePolicies.Security.ThreatKeysMatchTests);
    }

    /// <summary>
    /// Key → state cell (the fourth cell) of the rows whose first cell is only a key in backticks.
    /// A row whose key cell carries a note after the key (the accepted remainder of the row above) is not a key of its own.
    /// </summary>
    private static Dictionary<string, string> ThreatStates(IEnumerable<string> lines) =>
        lines.Select(line => ThreatRowPattern().Match(line))
            .Where(match => match.Success)
            .ToDictionary(match => match.Groups["key"].Value, match => match.Groups["state"].Value.Trim(), StringComparer.Ordinal);

    [GeneratedRegex(@"^\|\s*`(?<key>[a-z][a-z-]*)`\s*\|[^|]*\|[^|]*\|(?<state>[^|]*)\|")]
    private static partial Regex ThreatRowPattern();

    [GeneratedRegex("""Trait\(\s*"Threat"\s*,\s*"(?<key>[^"]*)"\s*\)""")]
    private static partial Regex ThreatTraitPattern();
}
