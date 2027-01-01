using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>Requires the namespace of the types under <c>tests/</c> to be the one their folder gives (RTD1610).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NamespaceFolderAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Code written in the shape of user code: apps the tests start, and input of the transformation.</summary>
    private static readonly string[] UserShapedFolders = ["Debuggees", "Fixtures/Transformation/Corpus"];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.NamespaceMatchesFolder);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.NamespaceDeclaration, SyntaxKind.FileScopedNamespaceDeclaration);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var declaration = (BaseNamespaceDeclarationSyntax)context.Node;
        if (TestLayout.Of(declaration.SyntaxTree) is not { } layout ||
            UserShapedFolders.Any(folder => IsWithin(layout.Folder, folder)) ||
            !declaration.Members.Any(member => member is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
            return;

        var actual = context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken)?.ToDisplayString();
        var expected = NamespaceOf(layout.Folder);
        if (actual != expected)
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.TestCode.NamespaceMatchesFolder,
                declaration.Name.GetLocation(),
                $"namespace {actual}: the folder tests/{layout.Folder} gives {expected}"));
    }

    private static string NamespaceOf(string folder) =>
        (GovernanceScope.TestAssemblyPrefix + folder.Replace('/', '.')).TrimEnd('.');

    private static bool IsWithin(string folder, string parent) =>
        folder == parent || folder.StartsWith(parent + "/", StringComparison.Ordinal);
}
