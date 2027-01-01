using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Recording;

/// <summary>Checks the shape of entry points that leave a mark: an entry point with [LeavesMark] calls the sink or another entry point (RTD1802). In a catch and in an entry point, the log comes after the mark (RTD1803).</summary>
/// <remarks>
/// A human reads the content of a sink ([MarkSink]) (it writes to a field or creates a value, so syntax cannot decide whether that is a mark).
/// RTD1803 checks only places that have a call that leaves a mark (if there is none, RTD1801 covers it). The mark comes first so that it remains even if the log throws.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MarkPortShapeAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Recording.MarkPortReachesSink, GovernanceRules.Recording.MarkBeforeLog);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            start.RegisterSyntaxNodeAction(AnalyzeMember, SyntaxKind.MethodDeclaration, SyntaxKind.ConstructorDeclaration);
            start.RegisterSyntaxNodeAction(AnalyzeCatch, SyntaxKind.CatchClause);
        });
    }

    private static void AnalyzeMember(SyntaxNodeAnalysisContext context)
    {
        var member = (BaseMethodDeclarationSyntax)context.Node;
        SyntaxNode? body = (SyntaxNode?)member.Body ?? member.ExpressionBody;
        if (body == null || !GovernanceScope.IsWrittenByUs(member.SyntaxTree) ||
            context.SemanticModel.GetDeclaredSymbol(member) is not { } symbol ||
            !MarkPorts.HasAttribute(symbol, GovernanceRules.Recording.LeavesMarkAttributeName))
            return;

        var executed = MarkPorts.ExecutedNodes(body).ToList();
        if (!executed.Any(node => MarkPorts.IsMarkPortCall(node, context.SemanticModel)))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.Recording.MarkPortReachesSink, Identifier(member).GetLocation(),
                $"Entry point that leaves a mark but calls neither a sink nor another entry point: {Identifier(member).ValueText}"));
        }

        ReportLogsBeforeMark(context, executed, Identifier(member).ValueText);
    }

    private static void AnalyzeCatch(SyntaxNodeAnalysisContext context)
    {
        var tree = context.Node.SyntaxTree;
        if (!GovernanceScope.IsWrittenByUs(tree) || !MarkPorts.ScopeFolders.Any(folder => GovernanceScope.IsUnder(tree, folder)))
            return;

        var clause = (CatchClauseSyntax)context.Node;
        var member = clause.Ancestors().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (member != null && context.SemanticModel.GetDeclaredSymbol(member) is { } symbol &&
            MarkPorts.HasAttribute(symbol, GovernanceRules.Recording.LeavesMarkAttributeName))
            return; // A catch inside an entry point is checked as part of the whole entry point (AnalyzeMember)

        var owner = member != null ? Identifier(member).ValueText : "?";
        ReportLogsBeforeMark(context, MarkPorts.ExecutedNodes(clause.Block).ToList(), $"catch in {owner}");
    }

    private static void ReportLogsBeforeMark(SyntaxNodeAnalysisContext context, IReadOnlyList<SyntaxNode> executed, string where)
    {
        var firstMark = executed.Where(node => MarkPorts.IsMarkPortCall(node, context.SemanticModel)).Select(node => node.SpanStart).DefaultIfEmpty(-1).Min();
        if (firstMark < 0)
            return;

        foreach (var log in executed.Where(node => node.SpanStart < firstMark && MarkPorts.IsLogCall(node, context.SemanticModel)))
        {
            context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.Recording.MarkBeforeLog, log.GetLocation(), $"Log before the mark: {where}"));
        }
    }

    private static SyntaxToken Identifier(BaseMethodDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax method => method.Identifier,
        ConstructorDeclarationSyntax constructor => constructor.Identifier,
        _ => member.GetFirstToken(),
    };
}
