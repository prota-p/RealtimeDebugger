using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>Reflection rule that checks that the public types of the given namespace can be reached transitively from the public member signatures of the public surface (the root types).</summary>
/// <remarks>
/// Applies "only the surface the host touches is public" to the Domain layer. A Domain type that cannot be reached from the public surface can be internal (tests use InternalsVisibleTo).
/// Reaching recursively collects the types that appear in the signatures of public methods / properties / fields / events / constructors (including generic type arguments, array elements, base types, implemented interfaces and nested types).
/// When an abstract type is reached, its public derived types are also regarded as reached (the side that reads a value of the abstract type cannot read the content without branching on the derived type).
/// </remarks>
public static class PublicSurfaceReachabilityRule
{
    public static RuleResult ShouldBeReachableFrom(
        Assembly assembly,
        string publicSurfaceNamespacePrefix,
        string checkedNamespacePrefix,
        RuleIdentity identity)
    {
        var exported = assembly.GetExportedTypes();
        var roots = exported
            .Where(type => type.Namespace?.StartsWith(publicSurfaceNamespacePrefix, StringComparison.Ordinal) == true);
        var reachable = new HashSet<Type>();
        var queue = new Queue<Type>(roots);
        while (queue.Count > 0)
        {
            var type = queue.Dequeue();
            var derived = type.IsAbstract && type.IsClass ? exported.Where(candidate => candidate.BaseType == type) : [];
            foreach (var referenced in ReferencedTypes(type).SelectMany(Expand).Concat(derived))
            {
                if (referenced.Assembly == assembly && reachable.Add(referenced))
                {
                    queue.Enqueue(referenced);
                }
            }
        }

        var findings = exported
            .Where(type => type.Namespace?.StartsWith(checkedNamespacePrefix, StringComparison.Ordinal) == true)
            .Where(type => !type.IsNested && !reachable.Contains(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .Select(type => new RuleFinding(type.FullName!, "Public type that cannot be reached from the public surface"))
            .ToList();

        return RuleResults.From(identity, findings);
    }

    private static IEnumerable<Type> ReferencedTypes(Type type)
    {
        const BindingFlags PublicMembers = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        if (type.BaseType != null)
        {
            yield return type.BaseType;
        }

        foreach (var iface in type.GetInterfaces())
        {
            yield return iface;
        }

        foreach (var nested in type.GetNestedTypes(BindingFlags.Public))
        {
            yield return nested;
        }

        foreach (var method in type.GetMethods(PublicMembers))
        {
            yield return method.ReturnType;
            foreach (var parameter in method.GetParameters())
            {
                yield return parameter.ParameterType;
            }
        }

        foreach (var constructor in type.GetConstructors(PublicMembers))
        {
            foreach (var parameter in constructor.GetParameters())
            {
                yield return parameter.ParameterType;
            }
        }

        foreach (var property in type.GetProperties(PublicMembers))
        {
            yield return property.PropertyType;
        }

        foreach (var field in type.GetFields(PublicMembers))
        {
            yield return field.FieldType;
        }

        foreach (var eventInfo in type.GetEvents(PublicMembers))
        {
            if (eventInfo.EventHandlerType != null)
            {
                yield return eventInfo.EventHandlerType;
            }
        }
    }

    /// <summary>Expands generic type arguments, array elements and byref, and enumerates all the declared types that appear (open generic definitions).</summary>
    private static IEnumerable<Type> Expand(Type type)
    {
        if (type.IsByRef || type.IsArray || type.IsPointer)
        {
            return type.GetElementType() is { } element ? Expand(element) : [];
        }

        if (type.IsGenericParameter)
        {
            return [];
        }

        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            return [type.GetGenericTypeDefinition(), .. type.GetGenericArguments().SelectMany(Expand)];
        }

        return [type];
    }
}
