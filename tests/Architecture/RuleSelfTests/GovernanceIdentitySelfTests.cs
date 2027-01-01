using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.Diagnostics;
using RealtimeDebugger.Tests.Architecture.Analyzers;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Policies;

namespace RealtimeDebugger.Tests.Architecture.RuleSelfTests;

/// <summary>
/// Rule identities do not overlap even though they are divided into 2 systems (Analyzer and Policies).
/// The authority for rules that read source is the descriptor of the Analyzer, and for rules that check artifacts it is Policies; the same permanent ID must not appear in both.
/// </summary>
public partial class GovernanceIdentitySelfTests
{
    [Fact]
    public void AnalyzerRules_ShouldUseGovernanceIds_AndNotOverlapPolicies()
    {
        var descriptors = typeof(GovernanceRules).Assembly.GetTypes()
            .Where(type => typeof(DiagnosticAnalyzer).IsAssignableFrom(type) && !type.IsAbstract)
            .SelectMany(type => ((DiagnosticAnalyzer)Activator.CreateInstance(type)!).SupportedDiagnostics)
            .ToList();

        Assert.NotEmpty(descriptors);
        Assert.All(descriptors, descriptor =>
        {
            Assert.Matches(DiagnosticIdPattern(), descriptor.Id);
            Assert.Matches(ArchIdPattern(), GovernanceRules.ArchId(descriptor));
        });
        Assert.Equal(descriptors.Count, descriptors.Select(descriptor => descriptor.Id).Distinct().Count());
        Assert.Empty(descriptors.Select(GovernanceRules.ArchId).Intersect(PolicyIds()));
    }

    private static IEnumerable<string> PolicyIds() =>
        typeof(ArchitecturePolicies).GetNestedTypes()
            .SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(field => field.FieldType == typeof(RuleIdentity))
            .Select(field => ((RuleIdentity)field.GetValue(null)!).Id);

    [GeneratedRegex(@"^RTD1\d{3}$")]
    private static partial Regex DiagnosticIdPattern();

    [GeneratedRegex(@"^Arch\.[A-Za-z]+\.[A-Za-z]+$")]
    private static partial Regex ArchIdPattern();
}
