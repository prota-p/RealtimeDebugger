using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>
/// Forbids using Harness from the unit and governance layers of OS-dependent tests (<c>tests/Platforms/&lt;OS&gt;/Unit/</c>, <c>Architecture/</c>) (RTD1607).
/// </summary>
/// <remarks>
/// In OS-dependent tests, the folders of the layers live together in one project, so project references cannot block it.
/// Judged by the symbol a name points to, so a use with only the type name after a using is also caught.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LayerReferenceAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.LayerReference);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSemanticModelAction(Analyze);
        });
    }

    private static void Analyze(SemanticModelAnalysisContext context)
    {
        var tree = context.SemanticModel.SyntaxTree;
        if (TestLayout.Of(tree) is not { } layout || !layout.IsPlatformLayer("Unit", "Architecture"))
            return;

        foreach (var name in tree.GetRoot(context.CancellationToken).DescendantNodes().OfType<SimpleNameSyntax>())
        {
            // The name in a namespace declaration is not a use
            if (name.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>() is { } declaration && declaration.Name.Span.Contains(name.Span))
                continue;

            var used = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol switch
            {
                INamespaceSymbol ns when IsHarness(ns) => ns.ToDisplayString(),
                INamedTypeSymbol type when type is not IErrorTypeSymbol && IsHarness(type.ContainingNamespace) => type.ToDisplayString(),
                _ => null,
            };

            if (used is not null)
                context.ReportDiagnostic(Diagnostic.Create(
                    GovernanceRules.TestCode.LayerReference, name.GetLocation(), $"Use of {GovernanceScope.HarnessAssemblyName}: {used}"));
        }
    }

    private static bool IsHarness(INamespaceSymbol? ns)
    {
        var name = ns?.ToDisplayString();
        return name == GovernanceScope.HarnessAssemblyName ||
               name?.StartsWith(GovernanceScope.HarnessAssemblyName + ".", StringComparison.Ordinal) == true;
    }
}
