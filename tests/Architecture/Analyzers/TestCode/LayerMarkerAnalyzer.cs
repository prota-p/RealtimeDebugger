using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>
/// Requires the layer mark of a test (xUnit trait, <c>Explicit</c>) to match the layer of its folder (RTD1605).
/// </summary>
/// <remarks>
/// Integration (<c>tests/Integration/</c>), browser (<c>tests/Browser/</c>) and OS-dependent real environment (<c>tests/Platforms/&lt;OS&gt;/RealEnvironment/</c>): the Integration trait on classes that have tests.
/// Real environment (<c>tests/RealEnvironment/</c>) and benchmarks (<c>tests/Benchmarks/</c>): every test is <c>Explicit = true</c>.
/// Unit (<c>tests/Unit/</c>) and governance (<c>tests/Architecture/</c>): no Integration trait on either classes or methods.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LayerMarkerAnalyzer : DiagnosticAnalyzer
{
    private const string IntegrationTrait = "[Trait(\"" + TestSymbols.CategoryTrait + "\", \"" + TestSymbols.IntegrationTraitValue + "\")]";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.LayerMarker);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsTestCode(start.Compilation))
                return;

            start.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
            start.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (LayoutOf(type) is not { } layout)
            return;

        var hasIntegrationTrait = type.GetAttributes().Any(TestSymbols.IsIntegrationTrait);

        if ((layout.IsTopLevel("Integration", "Browser") || layout.IsPlatformLayer("RealEnvironment")) &&
            !hasIntegrationTrait &&
            type.GetMembers().OfType<IMethodSymbol>().Any(TestSymbols.IsTestMethod))
            Report(context, type, $"{type.Name}: missing {IntegrationTrait}");

        if (layout.IsTopLevel("Unit", "Architecture") && hasIntegrationTrait)
            Report(context, type, $"{type.Name}: {IntegrationTrait} does not belong in this layer");
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (LayoutOf(method) is not { } layout)
            return;

        var attributes = method.GetAttributes();

        if (layout.IsTopLevel("RealEnvironment", "Benchmarks") &&
            attributes.Any(attribute => TestSymbols.IsTestAttribute(attribute) && !TestSymbols.IsExplicit(attribute)))
            Report(context, method, $"{method.Name}: missing Explicit = true");

        if (layout.IsTopLevel("Unit", "Architecture") && attributes.Any(TestSymbols.IsIntegrationTrait))
            Report(context, method, $"{method.Name}: {IntegrationTrait} does not belong in this layer");
    }

    private static TestLayout? LayoutOf(ISymbol symbol) =>
        symbol.Locations.FirstOrDefault(location => location.IsInSource)?.SourceTree is { } tree ? TestLayout.Of(tree) : null;

    private static void Report(SymbolAnalysisContext context, ISymbol symbol, string reason) =>
        context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.TestCode.LayerMarker, symbol.Locations[0], reason));
}
