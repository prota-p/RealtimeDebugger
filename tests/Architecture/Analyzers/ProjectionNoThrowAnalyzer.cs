using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers;

/// <summary>
/// Forbids <c>throw</c> in the folders for pure functions of the UI (Projections = RTD1402, operation lists = RTD1404). Checks both the statement <c>throw</c> and the expression <c>throw</c>.
/// </summary>
/// <remarks>
/// Both run on every draw and every open, so a throw brings down the whole screen. A "should never come" branch must also fall back to showing nothing, changing nothing, or an empty list.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProjectionNoThrowAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Folders, and the diagnostic for when a throw is found there.</summary>
    private static readonly (string Folder, DiagnosticDescriptor Descriptor)[] NoThrowFolders =
    [
        (GovernanceScope.ProjectionsFolder, GovernanceRules.Ui.ProjectionsDoNotThrow),
        (GovernanceScope.OperationMenusFolder, GovernanceRules.Ui.OperationMenusDoNotThrow),
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Ui.ProjectionsDoNotThrow, GovernanceRules.Ui.OperationMenusDoNotThrow);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsModuleCode(start.Compilation))
                start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.ThrowStatement, SyntaxKind.ThrowExpression);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        foreach (var (folder, descriptor) in NoThrowFolders)
        {
            if (GovernanceScope.IsUnder(context.Node.SyntaxTree, folder))
                context.ReportDiagnostic(Diagnostic.Create(
                    descriptor,
                    context.Node.GetLocation(),
                    context.Node.IsKind(SyntaxKind.ThrowExpression) ? "throw expression" : "throw statement"));
        }
    }
}
