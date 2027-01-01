using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Concurrency;

/// <summary>
/// Forbids direct calls to wall-clock APIs (such as <c>DateTime.Now</c> / <c>DateTimeOffset.UtcNow</c>) (RTD1101). Applied to modules.
/// </summary>
/// <remarks>
/// Property references are judged by symbol, so <c>using static</c>, aliases and full qualification are all caught, and our own types of the same name are not affected.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WallClockAnalyzer : DiagnosticAnalyzer
{
    /// <summary>BCL types that return wall-clock time (held by the Analyzer because this is a fact of the language platform, not a convention).</summary>
    private static readonly string[] WallClockTypeMetadataNames = ["System.DateTime", "System.DateTimeOffset"];

    private static readonly ImmutableHashSet<string> WallClockMemberNames = ImmutableHashSet.Create("Now", "UtcNow");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Concurrency.WallClock);

    public override void Initialize(AnalysisContext context)
    {
        // The C# of .razor (@code, expressions) becomes generated code, so generated code is read, and other generated code is excluded below
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            var wallClockTypes = WallClockTypeMetadataNames
                .Select(start.Compilation.GetTypeByMetadataName)
                .OfType<INamedTypeSymbol>()
                .ToImmutableArray();

            start.RegisterOperationAction(c => AnalyzePropertyReference(c, wallClockTypes), OperationKind.PropertyReference);
        });
    }

    private static void AnalyzePropertyReference(OperationAnalysisContext context, ImmutableArray<INamedTypeSymbol> wallClockTypes)
    {
        if (!GovernanceScope.IsWrittenByUs(context.Operation.Syntax.SyntaxTree))
            return;

        var property = ((IPropertyReferenceOperation)context.Operation).Property;
        if (WallClockMemberNames.Contains(property.Name) &&
            wallClockTypes.Contains(property.ContainingType, SymbolEqualityComparer.Default) &&
            !IsInsideNameOf(context.Operation))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.Concurrency.WallClock,
                context.Operation.Syntax.GetLocation(),
                $"Direct call to {property.ContainingType.Name}.{property.Name}"));
        }
    }

    /// <summary><c>nameof(DateTime.Now)</c> only takes the name and does not read the clock.</summary>
    private static bool IsInsideNameOf(IOperation operation)
    {
        for (var current = operation.Parent; current is not null; current = current.Parent)
        {
            if (current is INameOfOperation)
                return true;
        }
        return false;
    }
}
