using System.Reflection;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;

public sealed record ComponentInjection(Type Component, IReadOnlyList<Type> Injected);

/// <summary>
/// Rule that checks the injection (DI) of UI components from assembly metadata.
/// </summary>
/// <remarks>
/// Reads **the attributes the compiler generated**, not the `@inject` directives of the source. Catches both the directive and the
/// <c>[Inject]</c> attribute in the same way, and is not affected by comments, string literals or where line breaks fall
/// (more reliable than a text check, because `.razor` cannot be resolved in a hand-built Roslyn Compilation).
/// What counts as a component and which attribute counts as injection are policy, so the caller passes them as type names.
/// </remarks>
public static class ComponentInjectionRule
{
    public static IReadOnlyList<ComponentInjection> Scan(
        Assembly assembly,
        string componentBaseMetadataName,
        string injectAttributeMetadataName)
    {
        var componentBase = assembly.GetType(componentBaseMetadataName, throwOnError: false)
            ?? Type.GetType(componentBaseMetadataName, throwOnError: false)
            ?? ResolveFromReferences(assembly, componentBaseMetadataName)
            ?? throw new InvalidOperationException($"The type cannot be resolved: {componentBaseMetadataName}");

        var injectAttribute = ResolveFromReferences(assembly, injectAttributeMetadataName)
            ?? throw new InvalidOperationException($"The type cannot be resolved: {injectAttributeMetadataName}");

        var components = assembly.GetTypes()
            .Where(type => componentBase.IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false })
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .Select(type => new ComponentInjection(type, InjectedTypes(type, injectAttribute)))
            .ToList();

        ScanGuard.EnsureNotEmpty(components.Count, $"UI components of {assembly.GetName().Name}");

        return components;
    }

    public static RuleResult ShouldNotInjectAnything(
        IReadOnlyList<ComponentInjection> components,
        Func<Type, bool> isInScope,
        RuleIdentity identity)
    {
        var scoped = components.Where(component => isInScope(component.Component)).ToList();
        ScanGuard.EnsureNotEmpty(scoped.Count, $"Components to check for {identity.Id}");

        var findings = scoped
            .Where(component => component.Injected.Count > 0)
            .Select(component => new RuleFinding(
                component.Component.FullName ?? component.Component.Name,
                $"Injection: {string.Join(", ", component.Injected.Select(type => type.Name))}"))
            .ToList();

        return RuleResults.From(identity, findings);
    }

    public static RuleResult ShouldNotInjectExcept(
        IReadOnlyList<ComponentInjection> components,
        Func<Type, bool> isInScope,
        IReadOnlyCollection<string> allowedTypeNames,
        RuleIdentity identity)
    {
        var scoped = components.Where(component => isInScope(component.Component)).ToList();
        ScanGuard.EnsureNotEmpty(scoped.Count, $"Components to check for {identity.Id}");

        var findings = scoped
            .Select(component => (component, disallowed: component.Injected
                .Where(type => !allowedTypeNames.Contains(type.Name))
                .ToList()))
            .Where(entry => entry.disallowed.Count > 0)
            .Select(entry => new RuleFinding(
                entry.component.Component.FullName ?? entry.component.Component.Name,
                $"Injection that is not allowed: {string.Join(", ", entry.disallowed.Select(type => type.Name))}"))
            .ToList();

        return RuleResults.From(identity, findings);
    }

    public static RuleResult ShouldNotInjectAny(
        IReadOnlyList<ComponentInjection> components,
        Func<Type, bool> isInScope,
        IReadOnlyCollection<string> forbiddenTypeNames,
        RuleIdentity identity)
    {
        var scoped = components.Where(component => isInScope(component.Component)).ToList();
        ScanGuard.EnsureNotEmpty(scoped.Count, $"Components to check for {identity.Id}");

        var findings = scoped
            .Select(component => (component, forbidden: component.Injected
                .Where(type => forbiddenTypeNames.Contains(type.Name))
                .ToList()))
            .Where(entry => entry.forbidden.Count > 0)
            .Select(entry => new RuleFinding(
                entry.component.Component.FullName ?? entry.component.Component.Name,
                $"Forbidden injection: {string.Join(", ", entry.forbidden.Select(type => type.Name))}"))
            .ToList();

        return RuleResults.From(identity, findings);
    }

    private static IReadOnlyList<Type> InjectedTypes(Type component, Type injectAttribute) =>
        [.. component
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(property => property.IsDefined(injectAttribute, inherit: true))
            .Select(property => property.PropertyType)];

    private static Type? ResolveFromReferences(Assembly assembly, string metadataName) =>
        assembly.GetReferencedAssemblies()
            .Select(name => Assembly.Load(name).GetType(metadataName, throwOnError: false))
            .FirstOrDefault(type => type is not null);
}
