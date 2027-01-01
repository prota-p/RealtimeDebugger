using System;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>How to identify xUnit and bUnit symbols, shared by the rules for test code.</summary>
internal static class TestSymbols
{
    private const string FactAttributeMetadataName = "Xunit.FactAttribute";
    private const string TraitAttributeMetadataName = "Xunit.TraitAttribute";
    private const string BunitNamespace = "Bunit";
    private const string BunitWaitPrefix = "WaitFor";

    /// <summary>Mark of the Integration layer (<c>[Trait("Category", "Integration")]</c>).</summary>
    public const string CategoryTrait = "Category";
    public const string IntegrationTraitValue = "Integration";

    /// <summary>Test attribute (<c>[Fact]</c> / <c>[Theory]</c>. <c>Theory</c> inherits from <c>Fact</c>).</summary>
    public static bool IsTestAttribute(AttributeData attribute) =>
        Inherits(attribute.AttributeClass, FactAttributeMetadataName);

    public static bool IsTestMethod(IMethodSymbol method) => method.GetAttributes().Any(IsTestAttribute);

    /// <summary>Whether this is <c>[Trait("Category", "Integration")]</c>.</summary>
    public static bool IsIntegrationTrait(AttributeData attribute) =>
        attribute.AttributeClass?.ToDisplayString() == TraitAttributeMetadataName &&
        attribute.ConstructorArguments.Length == 2 &&
        attribute.ConstructorArguments[0].Value as string == CategoryTrait &&
        attribute.ConstructorArguments[1].Value as string == IntegrationTraitValue;

    public static bool IsExplicit(AttributeData attribute) =>
        attribute.NamedArguments.Any(argument => argument.Key == "Explicit" && argument.Value.Value is true);

    /// <summary>bUnit render wait (<c>WaitFor…</c> in the <c>Bunit</c> namespace).</summary>
    public static bool IsRenderWait(IMethodSymbol method) =>
        method.Name.StartsWith(BunitWaitPrefix, StringComparison.Ordinal) &&
        method.ContainingType.ContainingNamespace is { Name: BunitNamespace, ContainingNamespace.IsGlobalNamespace: true };

    private static bool Inherits(INamedTypeSymbol? type, string metadataName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == metadataName)
                return true;
        }
        return false;
    }
}
