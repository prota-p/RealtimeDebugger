using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Conversion;

/// <summary>
/// Forbids constructing a Protocol message (a type that implements <c>Google.Protobuf.IMessage</c>) outside Application/Conversion (RTD1203).
/// </summary>
/// <remarks>
/// Applied only to modules that have Application/Conversion (Instrumentation, Observation).
/// Protocol is out of scope because it is the side that defines the messages, and modules without Conversion because they have no folder for mapping.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MessageConstructionAnalyzer : DiagnosticAnalyzer
{
    private const string MessageInterfaceMetadataName = "Google.Protobuf.IMessage";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Conversion.MessageConstruction);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation) ||
                !GovernanceScope.HasSourcesUnder(start.Compilation, GovernanceScope.ConversionFolder) ||
                start.Compilation.GetTypeByMetadataName(MessageInterfaceMetadataName) is not { } messageInterface)
                return;

            start.RegisterOperationAction(c => Analyze(c, messageInterface), OperationKind.ObjectCreation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol messageInterface)
    {
        if (GovernanceScope.IsUnder(context.Operation.Syntax.SyntaxTree, GovernanceScope.ConversionFolder) ||
            context.Operation.Type is not { } createdType ||
            !createdType.AllInterfaces.Contains(messageInterface, SymbolEqualityComparer.Default))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            GovernanceRules.Conversion.MessageConstruction, context.Operation.Syntax.GetLocation(), $"Constructed type: {createdType.Name}"));
    }
}
