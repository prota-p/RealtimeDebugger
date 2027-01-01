using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Concurrency;

/// <summary>Forbids async void methods and local functions (RTD1102). Applied to modules.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AsyncVoidAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Concurrency.AsyncVoid);

    public override void Initialize(AnalysisContext context)
    {
        // The C# of .razor (@code, expressions) becomes generated code, so generated code is read, and other generated code is excluded below
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            start.RegisterSyntaxNodeAction(
                c => Analyze(c, ((MethodDeclarationSyntax)c.Node).Modifiers, ((MethodDeclarationSyntax)c.Node).ReturnType,
                    ((MethodDeclarationSyntax)c.Node).Identifier, "method"),
                SyntaxKind.MethodDeclaration);
            start.RegisterSyntaxNodeAction(
                c => Analyze(c, ((LocalFunctionStatementSyntax)c.Node).Modifiers, ((LocalFunctionStatementSyntax)c.Node).ReturnType,
                    ((LocalFunctionStatementSyntax)c.Node).Identifier, "local function"),
                SyntaxKind.LocalFunctionStatement);
        });
    }

    private static void Analyze(
        SyntaxNodeAnalysisContext context, SyntaxTokenList modifiers, TypeSyntax returnType, SyntaxToken identifier, string kind)
    {
        if (!GovernanceScope.IsWrittenByUs(context.Node.SyntaxTree))
            return;

        if (modifiers.Any(SyntaxKind.AsyncKeyword) &&
            returnType is PredefinedTypeSyntax predefined && predefined.Keyword.IsKind(SyntaxKind.VoidKeyword))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.Concurrency.AsyncVoid, identifier.GetLocation(), $"async void {kind}: {identifier.ValueText}"));
        }
    }
}
