using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Transformation;

/// <summary>
/// Forbids the Mono.Cecil APIs that search or shift the whole instruction list of a method body on every call (RTD1001). Applied to modules.
/// </summary>
/// <remarks>
/// Called once per statement, each of them makes weaving quadratic in the size of a method: the insertions and removals of <c>ILProcessor</c>,
/// <c>OptimizeMacros</c> (recomputes all offsets for every branch it shortens), and the searches and edits in the middle of <c>Collection&lt;Instruction&gt;</c>.
/// Appending and clearing are not forbidden. Judged by symbol, so our own methods of the same names are not affected.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InstructionEditAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> ProcessorMethods = ImmutableHashSet.Create("InsertBefore", "InsertAfter", "Replace", "Remove", "RemoveAt");

    private static readonly ImmutableHashSet<string> CollectionMethods = ImmutableHashSet.Create("Insert", "Remove", "RemoveAt", "IndexOf", "Contains");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Transformation.LinearInstructionEdits);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation))
                return;

            start.RegisterOperationAction(AnalyzeInvocation, OperationKind.Invocation);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;
        method = method.ReducedFrom ?? method;
        var type = method.ContainingType;
        if (type is null)
            return;

        var banned = (Namespace(type), type.Name) switch
        {
            ("Mono.Cecil.Cil", "ILProcessor") => ProcessorMethods.Contains(method.Name),
            ("Mono.Cecil.Rocks", "MethodBodyRocks") => method.Name == "OptimizeMacros",
            ("Mono.Collections.Generic", "Collection") => CollectionMethods.Contains(method.Name) && IsInstruction(type.TypeArguments),
            _ => false,
        };
        if (banned)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.Transformation.LinearInstructionEdits,
                context.Operation.Syntax.GetLocation(),
                $"Call to {type.Name}.{method.Name}"));
        }
    }

    private static bool IsInstruction(ImmutableArray<ITypeSymbol> typeArguments) =>
        typeArguments.Length == 1 && typeArguments[0].Name == "Instruction" && Namespace(typeArguments[0]) == "Mono.Cecil.Cil";

    private static string Namespace(ITypeSymbol type) => type.ContainingNamespace?.ToDisplayString() ?? "";
}
