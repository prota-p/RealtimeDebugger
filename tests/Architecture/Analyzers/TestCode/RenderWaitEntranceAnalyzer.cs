using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>Checks how the bUnit render waits (<c>WaitFor…</c>) are called (RTD1608).</summary>
/// <remarks>
/// Integration (<c>tests/Integration/</c>) must not call them outside the entry point (<c>RenderWaits</c>). The entry point is excluded with <c>#pragma</c>.
/// Unit (<c>tests/Unit/</c>) must always pass the limit argument (the <c>TimeSpan</c> argument). It must not rely on the default limit of bUnit.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RenderWaitEntranceAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.RenderWaitEntrance);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsTestCode(start.Compilation) &&
                start.Compilation.GetTypeByMetadataName("System.TimeSpan") is { } timeSpan)
                start.RegisterOperationAction(c => Analyze(c, timeSpan), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol timeSpan)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!TestSymbols.IsRenderWait(invocation.TargetMethod) ||
            TestLayout.Of(invocation.Syntax.SyntaxTree) is not { } layout)
            return;

        var callee = invocation.TargetMethod.Name;

        if (layout.IsTopLevel("Integration"))
            Report(context, $"Render wait outside the entrance: {callee}");
        else if (layout.IsTopLevel("Unit") && !PassesTimeout(invocation, timeSpan))
            Report(context, $"Render wait without a limit argument: {callee}");
    }

    /// <summary>Whether a value is passed explicitly to a <c>TimeSpan</c> parameter (including <c>TimeSpan?</c>) (leaving the default value does not count as passing).</summary>
    private static bool PassesTimeout(IInvocationOperation invocation, INamedTypeSymbol timeSpan) =>
        invocation.Arguments.Any(argument =>
            argument.ArgumentKind == ArgumentKind.Explicit &&
            argument.Parameter is { } parameter &&
            SymbolEqualityComparer.Default.Equals(WithoutNullable(parameter.Type), timeSpan));

    private static ITypeSymbol WithoutNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    private static void Report(OperationAnalysisContext context, string reason) =>
        context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.TestCode.RenderWaitEntrance, context.Operation.Syntax.GetLocation(), reason));
}
