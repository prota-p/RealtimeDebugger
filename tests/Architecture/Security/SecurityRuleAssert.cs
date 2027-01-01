using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Security;

/// <summary>The assertion of the security rules, with the failure message that names the rule and how to fix it.</summary>
internal static class SecurityRuleAssert
{
    public static void AssertNoViolations(IReadOnlyList<string> violations, RuleIdentity identity) =>
        Assert.True(
            violations.Count == 0,
            $"[{identity.Id}] {identity.Description}\n" +
            $"Violations:\n{string.Join("\n", violations.Order(StringComparer.Ordinal).Select(violation => "  " + violation))}\n" +
            $"Rule: search the documents for {identity.Id} to read the rule\n" +
            $"Fix: {identity.FixGuidance}");
}
