using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.ExternalShape;

/// <summary>Identifies the marks and fields of an External Shape. Shared by RTD1901 to 1904.</summary>
internal static class ExternalShapes
{
    public static bool IsMarked(ITypeSymbol type) =>
        type.OriginalDefinition.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == GovernanceRules.ExternalShape.AttributeName);

    /// <summary>Whether the type is in the source of this Compilation (the mark is not left in the artifacts, so types of another module are checked in the build of that module).</summary>
    public static bool IsDeclaredHere(ITypeSymbol type) =>
        type.OriginalDefinition.Locations.Any(location => location.IsInSource);

    /// <summary>Fields that serialization reads and writes (public, instance, with a getter, without [JsonIgnore]).</summary>
    public static IEnumerable<IPropertySymbol> SerializedProperties(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IPropertySymbol>().Where(property =>
            property.DeclaredAccessibility == Accessibility.Public &&
            !property.IsStatic &&
            !property.IsIndexer &&
            property.GetMethod != null &&
            !property.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "JsonIgnoreAttribute"));

    /// <summary>
    /// Collects, from the types the shape reaches, the types that need a mark (types of this Compilation). For arrays, Nullable, and BCL generic types such as collections, follows the type arguments.
    /// </summary>
    public static IEnumerable<INamedTypeSymbol> ReachedSolutionTypes(ITypeSymbol type)
    {
        var found = new List<INamedTypeSymbol>();
        Collect(type, found, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));
        return found;
    }

    private static void Collect(ITypeSymbol type, List<INamedTypeSymbol> found, HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type))
            return;

        switch (type)
        {
            case IArrayTypeSymbol array:
                Collect(array.ElementType, found, visited);
                return;
            case INamedTypeSymbol named:
                if (IsDeclaredHere(named))
                    found.Add((INamedTypeSymbol)named.OriginalDefinition);
                foreach (var argument in named.TypeArguments)
                    Collect(argument, found, visited);
                return;
        }
    }

    /// <summary>Serialization entry point (writes the type of the type argument to JSON, or reads it from JSON). The first type argument is that type.</summary>
    public static bool IsSerializationEntry(IMethodSymbol method)
    {
        if (!method.IsGenericMethod)
            return false;

        var owner = method.ContainingType?.ToDisplayString();
        return owner switch
        {
            "System.Text.Json.JsonSerializer" =>
                method.Name.StartsWith("Serialize", StringComparison.Ordinal) || method.Name.StartsWith("Deserialize", StringComparison.Ordinal),
            "Microsoft.AspNetCore.Http.HttpRequestJsonExtensions" => method.Name == "ReadFromJsonAsync",
            "Microsoft.AspNetCore.Http.HttpResponseJsonExtensions" => method.Name == "WriteAsJsonAsync",
            "Microsoft.AspNetCore.Http.Results" or "Microsoft.AspNetCore.Http.TypedResults" => method.Name == "Json",
            _ => false,
        };
    }
}
