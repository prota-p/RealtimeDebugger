using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>Reflection rule that checks that no type from the given namespace appears in public API signatures (method return values, parameters, constructor parameters).</summary>
public static class PublicApiSignatureRule
{
    /// <summary>Checks all public types of the target assemblies. The inside of generic type arguments is also judged recursively.</summary>
    public static RuleResult ShouldNotExposeNamespace(
        IReadOnlyCollection<Assembly> assemblies,
        string forbiddenNamespacePrefix,
        RuleIdentity identity)
    {
        var findings = new List<RuleFinding>();

        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetExportedTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (IsFromNamespace(method.ReturnType, forbiddenNamespacePrefix) ||
                        method.GetParameters().Any(p => IsFromNamespace(p.ParameterType, forbiddenNamespacePrefix)))
                    {
                        findings.Add(new RuleFinding($"{type.FullName}.{method.Name}"));
                    }
                }

                foreach (var ctor in type.GetConstructors())
                {
                    if (ctor.GetParameters().Any(p => IsFromNamespace(p.ParameterType, forbiddenNamespacePrefix)))
                        findings.Add(new RuleFinding($"{type.FullName}..ctor"));
                }
            }
        }

        return RuleResults.From(identity, findings);
    }

    private static bool IsFromNamespace(Type type, string namespacePrefix)
    {
        if (type.Namespace?.StartsWith(namespacePrefix, StringComparison.Ordinal) == true)
            return true;

        return type.IsGenericType && type.GetGenericArguments().Any(t => IsFromNamespace(t, namespacePrefix));
    }
}
