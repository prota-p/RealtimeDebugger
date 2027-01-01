using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;

/// <summary>
/// Rule that checks whether a Projection that takes the previous result (a method with a <c>previous</c> parameter) has a test that
/// "passing the previous result gives the same result as not passing it". The test declares itself with <c>[Trait("Cache", "TypeName.MethodName")]</c>.
/// </summary>
/// <remarks>
/// The previous result is a cache that a pane holds to draw faster, on the condition that removing it does not change the behavior.
/// Without a test on the Projection side that confirms this, a mistake that leaves old content is found only on a screen that happens to hit it.
/// </remarks>
public static partial class CachedProjectionRule
{
    public const string TraitName = "Cache";

    public static RuleResult Scan(string repositoryRoot, IEnumerable<string> projectionFiles, IEnumerable<string> testFiles, RuleIdentity identity)
    {
        var projections = projectionFiles.OrderBy(path => path, StringComparer.Ordinal).ToList();
        ScanGuard.EnsureNotEmpty(projections.Count, $"Projections to check for {identity.Id}");

        var methods = projections
            .SelectMany(path => CachedMethods(File.ReadAllText(path)).Select(method => (Method: method, Location: Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'))))
            .ToList();
        var claimed = testFiles
            .SelectMany(path => ClaimedMethods(File.ReadAllText(path)).Select(method => (Method: method, Location: Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'))))
            .ToList();

        return RuleResults.From(identity, Find(methods, claimed));
    }

    /// <summary>Returns Projections without a test, and tests that declare a Projection that does not exist (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(
        IReadOnlyList<(string Method, string Location)> methods, IReadOnlyList<(string Method, string Location)> claimed)
    {
        var tested = claimed.Select(claim => claim.Method).ToHashSet(StringComparer.Ordinal);
        var existing = methods.Select(method => method.Method).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. methods.Where(method => !tested.Contains(method.Method))
                .Select(method => new RuleFinding(method.Location, $"{method.Method} receives previous, but there is no test with [Trait(\"{TraitName}\", \"{method.Method}\")]")),
            .. claimed.Where(claim => !existing.Contains(claim.Method))
                .Select(claim => new RuleFinding(claim.Location, $"There is no Projection that receives previous for [Trait(\"{TraitName}\", \"{claim.Method}\")] to point to")),
        ];
    }

    /// <summary>Static methods in the source that have a <c>previous</c> parameter (<c>TypeName.MethodName</c>).</summary>
    public static IReadOnlyList<string> CachedMethods(string source)
    {
        var found = new List<string>();
        foreach (Match parameter in PreviousParameter().Matches(source))
        {
            var before = source[..parameter.Index];
            var method = StaticMethod().Matches(before).LastOrDefault();
            var type = StaticClass().Matches(before).LastOrDefault();
            if (method is not null && type is not null)
            {
                found.Add($"{type.Groups[1].Value}.{method.Groups[1].Value}");
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Projections that the test source declares (values of <c>[Trait("Cache", "…")]</c>).</summary>
    public static IReadOnlyList<string> ClaimedMethods(string source) =>
        [.. CacheTrait().Matches(source).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    // Matches only a parameter declaration (previous comes after a type, and next is , ) or a default value). An argument of a call (, previous)) has no type before it, so it does not match.
    [GeneratedRegex(@"[\w>\]]\??\s+previous\s*(?:=\s*(?:null|default))?[,)]")]
    private static partial Regex PreviousParameter();

    [GeneratedRegex(@"\bstatic\s+[^;={}()]*?\b(\w+)\s*\(")]
    private static partial Regex StaticMethod();

    [GeneratedRegex(@"\bstatic\s+class\s+(\w+)")]
    private static partial Regex StaticClass();

    [GeneratedRegex(@"\[Trait\(""Cache"",\s*""([^""]+)""\)\]")]
    private static partial Regex CacheTrait();
}
