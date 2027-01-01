using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Domain;

/// <summary>
/// Forbids types on the aggregate side (role tag is aggregate root, entity or internal part) from holding a domain service (RTD1505). Applied to modules.
/// </summary>
/// <remarks>
/// Checks the types of fields and auto-implemented properties (a computed property holds nothing, so it is not checked). Methods that take a service as a parameter are not checked (that is the prescribed form).
/// A service that holds another service is not checked (it is not an aggregate).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AggregateServiceFieldAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> AggregateSideRoles =
        ImmutableHashSet.Create(DomainRoles.AggregateRoot, DomainRoles.Entity, DomainRoles.AggregatePart);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Domain.AggregatesHoldNoServices);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsModuleCode(start.Compilation))
                start.RegisterSymbolAction(Analyze, SymbolKind.Field, SymbolKind.Property);
        });
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var declared = context.Symbol;
        var owner = declared.ContainingType;
        if (owner is null || DomainRoles.Of(owner) is not { } ownerRole || !AggregateSideRoles.Contains(ownerRole))
            return;

        var held = declared switch
        {
            IFieldSymbol { IsImplicitlyDeclared: false } field => field.Type,
            // Only auto-implemented properties (backed by a field). A computed property holds nothing
            IPropertySymbol property when owner.GetMembers().OfType<IFieldSymbol>()
                .Any(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property)) => property.Type,
            _ => null,
        };

        if (held is null || FindService(held) is not { } service)
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            GovernanceRules.Domain.AggregatesHoldNoServices,
            declared.Locations.FirstOrDefault() ?? Location.None,
            $"{owner.Name}.{declared.Name} holds {service.Name}"));
    }

    private static INamedTypeSymbol? FindService(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => FindService(array.ElementType),
        INamedTypeSymbol named when DomainRoles.Of(named) == DomainRoles.DomainService => named,
        INamedTypeSymbol named => named.TypeArguments.Select(FindService).FirstOrDefault(service => service is not null),
        _ => null,
    };
}
