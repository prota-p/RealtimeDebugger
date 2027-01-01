using RealtimeDebugger.Tests.Architecture.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;
using RealtimeDebugger.Tests.Architecture.Policies;
using static RealtimeDebugger.Tests.Architecture.Support.ArchitectureTestHelpers;

namespace RealtimeDebugger.Tests.Architecture.Comments;

/// <summary>Reasons at the places where a governance diagnostic is turned off. The scope is the product, the tests and the development tools (the snippets of the Analyzer self-tests are inside strings, so they are excluded).</summary>
public class SuppressionReasonTests
{
    private static readonly string[] Roots = ["src/", "tests/", "dev/"];
    private static readonly string[] Extensions = [".cs", ".razor"];
    private const string RuleSelfTests = "tests/Architecture/RuleSelfTests/";

    [Fact]
    public void GovernanceSuppressions_ShouldCarryAReason()
    {
        var repository = DocumentPolicy.Repository;
        var sources = repository.Files
            .Where(file => Roots.Any(root => file.StartsWith(root, StringComparison.Ordinal)))
            .Where(file => Extensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            .Where(file => !file.StartsWith(RuleSelfTests, StringComparison.Ordinal))
            .Select(file => (file, repository.Tree.Read(file)))
            .ToList();

        AssertSatisfied(SuppressionReasonRule.Scan(sources, ArchitecturePolicies.Comments.SuppressionHasReason));
    }
}
