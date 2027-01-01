using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers;

/// <summary>
/// Enforces that top-level classes in the folders for pure functions are static.
/// Applied to Application/Conversion (RTD1201), and to Projections (RTD1401) and the operation lists (RTD1403) of the UI.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StaticFolderAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Folders, and the diagnostic for when a non-static class is found there.</summary>
    private static readonly (string Folder, DiagnosticDescriptor Descriptor)[] StaticFolders =
    [
        (GovernanceScope.ConversionFolder, GovernanceRules.Conversion.StaticOnly),
        (GovernanceScope.ProjectionsFolder, GovernanceRules.Ui.ProjectionsStatic),
        (GovernanceScope.OperationMenusFolder, GovernanceRules.Ui.OperationMenusStatic),
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Conversion.StaticOnly, GovernanceRules.Ui.ProjectionsStatic, GovernanceRules.Ui.OperationMenusStatic);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsModuleCode(start.Compilation))
                start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.ClassDeclaration);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var declaration = (ClassDeclarationSyntax)context.Node;
        if (declaration.Parent is not (BaseNamespaceDeclarationSyntax or CompilationUnitSyntax) ||
            declaration.Modifiers.Any(SyntaxKind.StaticKeyword))
            return;

        foreach (var (folder, descriptor) in StaticFolders)
        {
            if (GovernanceScope.IsUnder(declaration.SyntaxTree, folder))
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor, declaration.Identifier.GetLocation(), $"Non-static class: {declaration.Identifier.ValueText}"));
        }
    }
}
