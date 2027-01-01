using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Domain;

/// <summary>
/// Requires the role tag attribute (RTD1501) and the name shape (RTD1503) on top-level types in the domain layer (under <c>Domain/</c>).
/// </summary>
/// <remarks>
/// Checked through the attributes of the type symbol, so for a partial type the attribute on any one declaration is enough. Nested types are out of scope.
/// Each module has the attribute as an internal type, so it is matched by name, not by type.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DomainTypeShapeAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(
            GovernanceRules.Domain.RoleTagRequired,
            GovernanceRules.Domain.AvoidedShapes);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsModuleCode(start.Compilation))
                start.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
        });
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.ContainingType is not null)
            return;

        var declaration = type.DeclaringSyntaxReferences
            .Select(reference => reference.GetSyntax(context.CancellationToken))
            .OfType<BaseTypeDeclarationSyntax>()
            .FirstOrDefault(syntax => GovernanceScope.IsUnder(syntax.SyntaxTree, GovernanceScope.DomainFolder));
        if (declaration is null)
            return;

        var qualifiedName = type.ToDisplayString();

        if (!type.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == GovernanceRules.Domain.RoleAttributeName))
            Report(GovernanceRules.Domain.RoleTagRequired, $"No role tag: {qualifiedName}");

        if (GovernanceRules.Domain.AvoidedShapeSuffixes.FirstOrDefault(suffix =>
                type.Name.Length > suffix.Length && type.Name.EndsWith(suffix, StringComparison.Ordinal)) is { } avoided)
            Report(GovernanceRules.Domain.AvoidedShapes, $"{qualifiedName}: shape to avoid Xxx{avoided}");

        void Report(DiagnosticDescriptor descriptor, string reason) =>
            context.ReportDiagnostic(Diagnostic.Create(descriptor, declaration.Identifier.GetLocation(), reason));
    }
}
