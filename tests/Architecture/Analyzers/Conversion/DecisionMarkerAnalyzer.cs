using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Conversion;

/// <summary>
/// Checks, by mechanical signs of decisions, that model mapping (Application/Conversion) stays a pure structural conversion (RTD1202).
/// The signs are a throw other than an argument guard, Validate / Ensure methods, and references to stateful collaborators.
/// </summary>
/// <remarks>
/// A throw and a reference to a collaborator are judged by symbol (not misled by full qualification, aliases, or a different type of the same name).
/// Validate / Ensure are judged by name, because the method naming convention itself is what is checked.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DecisionMarkerAnalyzer : DiagnosticAnalyzer
{
    private const string ArgumentGuardExceptionMetadataName = "System.ArgumentNullException";

    private static readonly string[] DecisionMethodPrefixes = ["Validate", "Ensure"];

    /// <summary>Type name suffixes that indicate state or a use case collaborator.</summary>
    private static readonly string[] CollaboratorTypeSuffixes = ["Repository", "Registry", "Service"];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Conversion.DecisionMarker);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation) ||
                start.Compilation.GetTypeByMetadataName(ArgumentGuardExceptionMetadataName) is not { } argumentGuardException)
                return;

            start.RegisterSemanticModelAction(c =>
            {
                if (GovernanceScope.IsUnder(c.SemanticModel.SyntaxTree, GovernanceScope.ConversionFolder))
                    AnalyzeTree(c, argumentGuardException);
            });
        });
    }

    private static void AnalyzeTree(SemanticModelAnalysisContext context, INamedTypeSymbol argumentGuardException)
    {
        var semanticModel = context.SemanticModel;
        var root = semanticModel.SyntaxTree.GetRoot(context.CancellationToken);

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case ThrowStatementSyntax thrown:
                    ReportIfDisallowedThrow(thrown, thrown.Expression);
                    break;
                case ThrowExpressionSyntax thrown:
                    ReportIfDisallowedThrow(thrown, thrown.Expression);
                    break;
                // Member calls such as List<T>.EnsureCapacity are out of scope. Only a direct call to a decision helper declared in the Converter counts as a sign
                case InvocationExpressionSyntax { Expression: SimpleNameSyntax invoked } invocation
                    when StartsWithDecisionPrefix(invoked.Identifier.ValueText):
                    Report(invocation, $"Decision method call: {invoked.Identifier.ValueText}");
                    break;
                case MethodDeclarationSyntax method when StartsWithDecisionPrefix(method.Identifier.ValueText):
                    Report(method, $"Decision method declaration: {method.Identifier.ValueText}");
                    break;
            }

            if (node is SimpleNameSyntax name &&
                ResolveReferencedType(semanticModel, name) is { } referencedType &&
                CollaboratorTypeSuffixes.Any(suffix => referencedType.Name.EndsWith(suffix, StringComparison.Ordinal)))
            {
                Report(name, $"Reference to state or a use case collaborator: {referencedType.Name}");
            }
        }

        void ReportIfDisallowedThrow(SyntaxNode node, ExpressionSyntax? expression)
        {
            if (expression is null)
                return;

            var thrownType = semanticModel.GetTypeInfo(expression, context.CancellationToken).Type;
            if (thrownType is null || SymbolEqualityComparer.Default.Equals(thrownType, argumentGuardException))
                return;

            Report(node, $"throw other than {argumentGuardException.Name}: {thrownType.Name}");
        }

        void Report(SyntaxNode node, string reason) =>
            context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.Conversion.DecisionMarker, node.GetLocation(), reason));
    }

    private static bool StartsWithDecisionPrefix(string name) =>
        DecisionMethodPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>Returns the "referenced type" that a name node points to. Treats the type itself, the type of a value, and the type that owns the called method in the same way.</summary>
    private static INamedTypeSymbol? ResolveReferencedType(SemanticModel semanticModel, SimpleNameSyntax name)
    {
        var candidate = semanticModel.GetSymbolInfo(name).Symbol switch
        {
            INamedTypeSymbol type => type,
            IFieldSymbol field => field.Type as INamedTypeSymbol,
            IPropertySymbol property => property.Type as INamedTypeSymbol,
            IParameterSymbol parameter => parameter.Type as INamedTypeSymbol,
            ILocalSymbol local => local.Type as INamedTypeSymbol,
            IMethodSymbol method => method.ContainingType,
            _ => null,
        };

        return candidate is IErrorTypeSymbol ? null : candidate;
    }
}
