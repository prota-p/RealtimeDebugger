using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.ExternalShape;

/// <summary>Missing marks of an External Shape: the type at a serialization entry point (RTD1901), and the types of the fields of a marked type (RTD1902).</summary>
/// <remarks>
/// If the type argument of the entry point is a type parameter of a generic method, looks only one level up at the callers of that method (the form of a formatter's <c>Serialize&lt;T&gt;</c>).
/// The mark is not left in the artifacts, so types of another module are checked in the build of that module.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExternalShapeMarkAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.ExternalShape.SerializedTypeMarked, GovernanceRules.ExternalShape.MemberTypeMarked);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            var forwarding = new ConcurrentDictionary<(IMethodSymbol Method, int Ordinal), byte>(new ForwardingComparer());
            var genericCalls = new ConcurrentBag<IInvocationOperation>();
            var direct = new ConcurrentBag<(ITypeSymbol Type, Location Location)>();

            start.RegisterOperationAction(operation =>
            {
                var invocation = (IInvocationOperation)operation.Operation;
                var method = invocation.TargetMethod;
                if (ExternalShapes.IsSerializationEntry(method))
                {
                    if (method.TypeArguments[0] is ITypeParameterSymbol { DeclaringMethod: { } declaring } parameter)
                        forwarding.TryAdd(((IMethodSymbol)declaring.OriginalDefinition, parameter.Ordinal), 0);
                    else
                        direct.Add((method.TypeArguments[0], invocation.Syntax.GetLocation()));
                }
                else if (method.IsGenericMethod && method.OriginalDefinition.Locations.Any(location => location.IsInSource))
                {
                    genericCalls.Add(invocation);
                }
            }, OperationKind.Invocation);

            start.RegisterCompilationEndAction(end =>
            {
                foreach (var (type, location) in direct)
                    ReportUnmarked(end, type, location);

                foreach (var invocation in genericCalls)
                {
                    var method = invocation.TargetMethod;
                    foreach (var parameter in method.OriginalDefinition.TypeParameters)
                    {
                        if (forwarding.ContainsKey((method.OriginalDefinition, parameter.Ordinal)) &&
                            method.TypeArguments[parameter.Ordinal] is not ITypeParameterSymbol)
                            ReportUnmarked(end, method.TypeArguments[parameter.Ordinal], invocation.Syntax.GetLocation());
                    }
                }
            });

            start.RegisterSymbolAction(AnalyzeMarkedType, SymbolKind.NamedType);
        });
    }

    private static void ReportUnmarked(CompilationAnalysisContext context, ITypeSymbol type, Location location)
    {
        foreach (var unmarked in ExternalShapes.ReachedSolutionTypes(type).Where(reached => !ExternalShapes.IsMarked(reached)))
            context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.ExternalShape.SerializedTypeMarked, location,
                $"Unmarked type used as JSON: {unmarked.ToDisplayString()}"));
    }

    private static void AnalyzeMarkedType(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!ExternalShapes.IsMarked(type) || !ExternalShapes.IsDeclaredHere(type))
            return;

        foreach (var property in ExternalShapes.SerializedProperties(type))
        {
            foreach (var unmarked in ExternalShapes.ReachedSolutionTypes(property.Type).Where(reached => !ExternalShapes.IsMarked(reached)))
                context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.ExternalShape.MemberTypeMarked,
                    property.Locations.FirstOrDefault(location => location.IsInSource) ?? Location.None,
                    $"Unmarked type of {type.Name}.{property.Name}: {unmarked.ToDisplayString()}"));
        }
    }

    private sealed class ForwardingComparer : IEqualityComparer<(IMethodSymbol Method, int Ordinal)>
    {
        public bool Equals((IMethodSymbol Method, int Ordinal) x, (IMethodSymbol Method, int Ordinal) y) =>
            x.Ordinal == y.Ordinal && SymbolEqualityComparer.Default.Equals(x.Method, y.Method);

        public int GetHashCode((IMethodSymbol Method, int Ordinal) obj) =>
            SymbolEqualityComparer.Default.GetHashCode(obj.Method) * 31 + obj.Ordinal;
    }
}
