using System.Reflection;
using NetArchTest.Rules;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.NetArch;

/// <summary>Assembly / namespace dependency rule based on NetArchTest. Converts violations to a <see cref="RuleResult"/> and returns it.</summary>
public static class NamespaceDependencyRule
{
    /// <summary>Checks that types under the given namespace do not depend on the target namespace (a fully qualified type name is also allowed).</summary>
    public static RuleResult ShouldNotDependOn(
        Assembly assembly,
        string sourceNamespace,
        string targetNamespace,
        RuleIdentity identity)
    {
        var predicates = Types.InAssembly(assembly)
            .That().ResideInNamespaceStartingWith(sourceNamespace);

        return Evaluate(
            predicates,
            predicates.ShouldNot().HaveDependencyOn(targetNamespace),
            identity,
            $"Types under {sourceNamespace} ({assembly.GetName().Name})");
    }

    public static RuleResult ShouldNotDependOnAny(
        Assembly assembly,
        string sourceNamespace,
        IReadOnlyCollection<string> targetTypeNames,
        RuleIdentity identity,
        IReadOnlyCollection<string>? excludedTypeNames = null)
    {
        var predicates = Types.InAssembly(assembly)
            .That().ResideInNamespaceStartingWith(sourceNamespace);

        foreach (var excluded in excludedTypeNames ?? [])
            predicates = predicates.And().DoNotHaveName(excluded);

        return Evaluate(
            predicates,
            predicates.ShouldNot().HaveDependencyOnAny([.. targetTypeNames]),
            identity,
            $"Types to check under {sourceNamespace} ({assembly.GetName().Name})");
    }

    /// <summary>Checks that one type identified by name does not depend on any of <paramref name="targetTypeNames"/> (fully qualified names).</summary>
    /// <remarks>
    /// The convention "types of the same role do not reference each other" cannot be expressed by piling up exclusions (types that are not targets also stay in the selection).
    /// The form is to narrow the checked type to one and pass all the others as forbidden targets.
    /// </remarks>
    public static RuleResult TypeShouldNotDependOnAny(
        Assembly assembly,
        string typeName,
        IReadOnlyCollection<string> targetTypeNames,
        RuleIdentity identity)
    {
        var predicates = Types.InAssembly(assembly).That().HaveName(typeName);

        return Evaluate(
            predicates,
            predicates.ShouldNot().HaveDependencyOnAny([.. targetTypeNames]),
            identity,
            $"Type {typeName} ({assembly.GetName().Name})");
    }

    private static RuleResult Evaluate(
        PredicateList predicates,
        ConditionList conditions,
        RuleIdentity identity,
        string scanSubject)
    {
        // If a namespace typo or the disappearance of a layer makes the selection empty, the dependency check passes through with zero violations.
        ScanGuard.EnsureNotEmpty(predicates.GetTypes().Count(), scanSubject);

        var result = conditions.GetResult();
        if (result.IsSuccessful)
            return RuleResult.Satisfied(identity);

        var findings = result.FailingTypes?
            .Select(type => new RuleFinding(type.FullName ?? type.Name))
            .ToList() ?? [];

        return RuleResults.From(identity, findings);
    }
}
