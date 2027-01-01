using System.Linq;
using Microsoft.CodeAnalysis;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Domain;

/// <summary>Reads the role tag on a type. Each module has both the attribute and the role enum as internal types, so they are matched by name, not by type.</summary>
internal static class DomainRoles
{
    public const string AggregateRoot = "AggregateRoot";
    public const string Entity = "Entity";
    public const string AggregatePart = "AggregatePart";
    public const string DomainService = "DomainService";

    /// <summary>Name of the role of the type (name of the enum member). Null if there is no tag. For a generic type, reads the tag on the definition.</summary>
    public static string? Of(INamedTypeSymbol type)
    {
        var attribute = type.OriginalDefinition.GetAttributes().FirstOrDefault(candidate =>
            candidate.AttributeClass?.Name == GovernanceRules.Domain.RoleAttributeName && candidate.ConstructorArguments.Length == 1);
        if (attribute is null)
            return null;

        var role = attribute.ConstructorArguments[0];
        return role.Type?.GetMembers().OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.HasConstantValue && Equals(field.ConstantValue, role.Value))?.Name;
    }
}
