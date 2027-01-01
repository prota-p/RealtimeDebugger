using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Domain;

/// <summary>
/// Keeps the internal parts of an aggregate (types whose role tag is <c>AggregatePart</c>) from leaving the domain layer (under <c>Domain/</c>) (RTD1504). Applied to modules.
/// </summary>
/// <remarks>
/// Checks 3 things: the type of a part is not public; no part appears in the type of a declaration outside the domain layer (fields, properties, method return values and parameters);
/// code outside the domain layer does not use members of a part (call, read, create).
/// A part received with <c>var</c> is also caught where its member is used. A <c>cref</c> in a comment is not checked (it only points and does not use).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AggregatePartConfinementAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Domain.AggregatePartsConfined);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            start.RegisterSymbolAction(AnalyzeType, SymbolKind.NamedType);
            start.RegisterSymbolAction(
                AnalyzeDeclaration, SymbolKind.Field, SymbolKind.Property, SymbolKind.Method);
            start.RegisterOperationAction(
                AnalyzeUse,
                OperationKind.Invocation,
                OperationKind.PropertyReference,
                OperationKind.FieldReference,
                OperationKind.ObjectCreation);
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.DeclaredAccessibility == Accessibility.Public && IsPart(type))
            Report(context.ReportDiagnostic, type.Locations.FirstOrDefault(), $"Public part: {type.ToDisplayString()}");
    }

    private static void AnalyzeDeclaration(SymbolAnalysisContext context)
    {
        var symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared || IsInDomain(symbol.Locations.FirstOrDefault()))
            return;

        switch (symbol)
        {
            case IFieldSymbol field:
                ReportIfPart(field.Type, field);
                break;
            case IPropertySymbol property:
                ReportIfPart(property.Type, property);
                break;
            // The get / set of a property is checked on the property side
            case IMethodSymbol { AssociatedSymbol: null } method:
                ReportIfPart(method.ReturnType, method);
                foreach (var parameter in method.Parameters)
                    ReportIfPart(parameter.Type, parameter);
                break;
        }

        void ReportIfPart(ITypeSymbol declared, ISymbol at)
        {
            if (FindPart(declared) is { } part)
                Report(context.ReportDiagnostic, at.Locations.FirstOrDefault(), $"Part in the type of a declaration: {part.Name} ({at.Name})");
        }
    }

    private static void AnalyzeUse(OperationAnalysisContext context)
    {
        var location = context.Operation.Syntax.GetLocation();
        if (IsInDomain(location))
            return;

        var (owner, member) = context.Operation switch
        {
            IInvocationOperation invocation => (invocation.TargetMethod.ContainingType, invocation.TargetMethod.Name),
            IPropertyReferenceOperation property => (property.Property.ContainingType, property.Property.Name),
            IFieldReferenceOperation field => (field.Field.ContainingType, field.Field.Name),
            IObjectCreationOperation creation => (creation.Type as INamedTypeSymbol, "new"),
            _ => (null, string.Empty),
        };

        if (owner is not null && IsPart(owner))
            Report(context.ReportDiagnostic, location, $"Use of a part: {owner.Name}.{member}");
    }

    private static void Report(System.Action<Diagnostic> report, Location? location, string reason) =>
        report(Diagnostic.Create(GovernanceRules.Domain.AggregatePartsConfined, location ?? Location.None, reason));

    private static bool IsInDomain(Location? location) =>
        location?.SourceTree is { } tree && GovernanceScope.IsUnder(tree, GovernanceScope.DomainFolder);

    /// <summary>Returns the part if there is one anywhere in the type itself, the array element or the type arguments (also catches <c>Dictionary&lt;Guid, Part&gt;</c> and <c>Part?</c>).</summary>
    private static INamedTypeSymbol? FindPart(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => FindPart(array.ElementType),
        INamedTypeSymbol named when IsPart(named) => named,
        INamedTypeSymbol named => named.TypeArguments.Select(FindPart).FirstOrDefault(part => part is not null),
        _ => null,
    };

    private static bool IsPart(INamedTypeSymbol type) => DomainRoles.Of(type) == DomainRoles.AggregatePart;
}
