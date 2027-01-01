using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Recording;

/// <summary>Stops a catch that exits with only a log, in the layers that carry facts (RTD1801).</summary>
/// <remarks>
/// The scope is Application, Domain and Infrastructure of Observation and Instrumentation, and State of the UI. Passes any one of: it throws; it calls an entry point that leaves a mark ([LeavesMark], [MarkSink]);
/// it catches only cancellation; it returns a value that is not null / default / false; it is inside a stop entry point (Dispose, DisposeAsync, StopAsync).
/// The content of functions made inside (lambdas, local functions) does not execute when the catch exits, so it is not counted.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoSilentCatchAnalyzer : DiagnosticAnalyzer
{
    private static readonly HashSet<string> StopMethodNames = new(StringComparer.Ordinal) { "Dispose", "DisposeAsync", "StopAsync" };

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Recording.NoSilentCatch);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            var cancellation = start.Compilation.GetTypeByMetadataName("System.OperationCanceledException");
            start.RegisterSyntaxNodeAction(c => Analyze(c, cancellation), SyntaxKind.CatchClause);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, INamedTypeSymbol? cancellation)
    {
        var tree = context.Node.SyntaxTree;
        if (!GovernanceScope.IsWrittenByUs(tree) || !MarkPorts.ScopeFolders.Any(folder => GovernanceScope.IsUnder(tree, folder)))
            return;

        var clause = (CatchClauseSyntax)context.Node;
        if (CatchesOnlyCancellation(clause, context.SemanticModel, cancellation) || IsInsideStopMethod(clause))
            return;

        var executed = MarkPorts.ExecutedNodes(clause.Block).ToList();
        if (executed.Any(node => node is ThrowStatementSyntax or ThrowExpressionSyntax) ||
            executed.OfType<ReturnStatementSyntax>().Any(statement => ReturnsNamedValue(statement.Expression)) ||
            executed.Any(node => MarkPorts.IsMarkPortCall(node, context.SemanticModel)))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            GovernanceRules.Recording.NoSilentCatch, clause.CatchKeyword.GetLocation(), $"catch that leaves no mark: {Describe(clause)}"));
    }

    private static bool CatchesOnlyCancellation(CatchClauseSyntax clause, SemanticModel model, INamedTypeSymbol? cancellation)
    {
        if (cancellation == null || clause.Declaration == null)
            return false;

        for (var type = model.GetTypeInfo(clause.Declaration.Type).Type; type != null; type = type.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(type, cancellation))
                return true;
        }

        return false;
    }

    private static bool IsInsideStopMethod(SyntaxNode node) =>
        node.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } method &&
        StopMethodNames.Contains(method.Identifier.ValueText);

    private static bool ReturnsNamedValue(ExpressionSyntax? expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;

        return expression != null && IsNotEmptyValue(expression);
    }

    private static bool IsNotEmptyValue(ExpressionSyntax expression) =>
        expression is not LiteralExpressionSyntax
        {
            RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression or (int)SyntaxKind.FalseLiteralExpression,
        } and not DefaultExpressionSyntax;

    private static string Describe(CatchClauseSyntax clause)
    {
        var member = clause.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            _ => "?",
        };
        return $"catch ({clause.Declaration?.Type.ToString() ?? "all"}) in {member}";
    }
}
