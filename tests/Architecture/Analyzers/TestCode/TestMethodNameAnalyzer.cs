using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>Requires the name of a test method (<c>[Fact]</c> / <c>[Theory]</c>) to contain the result (<c>_Should</c> + an uppercase letter) (RTD1603). The position of the condition does not matter.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestMethodNameAnalyzer : DiagnosticAnalyzer
{
    private const string ResultMarker = "_Should";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.MethodName);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSymbolAction(Analyze, SymbolKind.Method);
        });
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        var location = method.Locations[0];
        if (location.SourceTree is not { } tree || TestLayout.Of(tree) is null ||
            !TestSymbols.IsTestMethod(method) || HasResult(method.Name))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            GovernanceRules.TestCode.MethodName, location, $"{method.Name}: no result (_Should + a word starting with an uppercase letter)"));
    }

    private static bool HasResult(string name)
    {
        for (var index = name.IndexOf(ResultMarker, System.StringComparison.Ordinal);
             index >= 0;
             index = name.IndexOf(ResultMarker, index + 1, System.StringComparison.Ordinal))
        {
            var next = index + ResultMarker.Length;
            if (next < name.Length && char.IsUpper(name[next]))
                return true;
        }
        return false;
    }
}
