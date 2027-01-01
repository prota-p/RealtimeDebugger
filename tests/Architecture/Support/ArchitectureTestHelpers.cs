using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.NetArch;

namespace RealtimeDebugger.Tests.Architecture.Support;

/// <summary>Bridges the rule results of Governance to xUnit assertions (the assertions are owned by the Tests side).</summary>
public static class ArchitectureTestHelpers
{
    public static void AssertSatisfied(RuleResult result) =>
        Assert.True(result.IsSatisfied, result.FailureMessage);

    public static void AssertNamespaceShouldNotDependOn(
        Assembly assembly,
        string sourceNamespace,
        string targetNamespace,
        RuleIdentity identity) =>
        AssertSatisfied(NamespaceDependencyRule.ShouldNotDependOn(assembly, sourceNamespace, targetNamespace, identity));
}
