using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>Limit on the number of lines of a test file (RTD1604).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FileLengthAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.FileLength);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSyntaxTreeAction(Analyze);
        });
    }

    private static void Analyze(SyntaxTreeAnalysisContext context)
    {
        if (TestLayout.Of(context.Tree) is null)
            return;

        var lines = VisibleLineCount(context.Tree.GetText(context.CancellationToken));
        if (lines > GovernanceRules.TestCode.MaxFileLines)
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.TestCode.FileLength,
                Location.Create(context.Tree, new TextSpan(0, 0)),
                $"{lines} lines (limit {GovernanceRules.TestCode.MaxFileLines})"));
    }

    /// <summary>Number of lines visible in an editor (the empty line after the trailing newline is not counted).</summary>
    private static int VisibleLineCount(SourceText text)
    {
        var count = text.Lines.Count;
        return count > 0 && text.Lines[count - 1].Span.IsEmpty && text.Length > 0 ? count - 1 : count;
    }
}
