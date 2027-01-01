using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>
/// Forbids writing a namespace directly as a string in governance tests (RTD1606). Checks string literals and interpolated strings that start with <c>RealtimeDebugger.</c>.
/// </summary>
/// <remarks>
/// Applied to governance tests (<c>tests/Architecture/</c> except the mechanism in <c>Analyzers/</c> and <c>Governance/</c>,<c>tests/Platforms/&lt;OS&gt;/Architecture/</c>).
/// A namespace in a string does not follow renames and moves, and silently drops out of what is checked while no longer matching.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NamespaceLiteralAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.NoNamespaceLiteral);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.StringLiteralExpression, SyntaxKind.InterpolatedStringExpression);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (TestLayout.Of(context.Node.SyntaxTree) is not { } layout || !IsGovernanceTest(layout))
            return;

        var leadingText = context.Node switch
        {
            LiteralExpressionSyntax literal => literal.Token.ValueText,
            InterpolatedStringExpressionSyntax interpolated when interpolated.Contents.FirstOrDefault() is InterpolatedStringTextSyntax first =>
                first.TextToken.ValueText,
            _ => null,
        };

        if (leadingText?.StartsWith(GovernanceScope.ProductNamespacePrefix, StringComparison.Ordinal) == true)
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.TestCode.NoNamespaceLiteral, context.Node.GetLocation(), $"Namespace string: {context.Node}"));
    }

    private static bool IsGovernanceTest(TestLayout layout) =>
        (layout.IsTopLevel("Architecture") && layout.Next is not ("Analyzers" or "Governance")) ||
        layout.IsPlatformLayer("Architecture");
}
