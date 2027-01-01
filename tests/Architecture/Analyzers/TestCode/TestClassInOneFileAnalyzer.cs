using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>Forbids declaring a test class in more than one file (RTD1609).</summary>
/// <remarks>Counts the files, not the <c>partial</c> keyword, because source generators need <c>partial</c> on a class in a single file.</remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TestClassInOneFileAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.ClassInOneFile);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
        });
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.Locations.Length < 2 || !type.GetMembers().OfType<IMethodSymbol>().Any(TestSymbols.IsTestMethod))
            return;

        // Ordered by path, so that the place of the diagnostic does not depend on the order of compilation
        var declarations = type.Locations
            .Where(location => location.SourceTree is { } tree && TestLayout.Of(tree) is not null && GovernanceScope.IsWrittenByUs(tree))
            .GroupBy(location => location.SourceTree!.FilePath, StringComparer.Ordinal)
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .ToList();
        if (declarations.Count < 2)
            return;

        var files = string.Join(", ", declarations.Select(file => Path.GetFileName(file.Key)));
        context.ReportDiagnostic(Diagnostic.Create(
            GovernanceRules.TestCode.ClassInOneFile, declarations[0].First(), $"{type.Name}: declared in {declarations.Count} files ({files})"));
    }
}
