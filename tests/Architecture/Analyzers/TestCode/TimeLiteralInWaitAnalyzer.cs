using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.TestCode;

/// <summary>
/// Forbids writing the time of a wait or sleep directly as a literal (RTD1601), and declaring a time whose name contains Timeout (RTD1602).
/// </summary>
/// <remarks>
/// The time argument of a wait is identified by the parameter type of the called method (<c>TimeSpan</c>, or an <c>int</c> whose name contains millisecond).
/// Other methods of the same name (<c>controller.Wait(state, 3)</c>) and count arguments (<c>WaitForElements(selector, 3)</c>) are excluded by type.
/// Syntax alone cannot judge "whether that constant is really the window of a negative check", so the check goes only as far as making it have a name.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class TimeLiteralInWaitAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Calls treated as waits regardless of the receiver type (the time argument is identified by type, so other methods of the same name are not affected).</summary>
    private static readonly ImmutableHashSet<string> AnyReceiverWaits = ImmutableHashSet.Create("Wait", "WaitAsync", "Join");

    private const string TimeoutWord = "Timeout";
    private const string MillisecondWord = "millisecond";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.TestCode.TimeLiteralInWait, GovernanceRules.TestCode.TimeoutDeclaration);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsTestCode(start.Compilation) || WaitTypes.From(start.Compilation) is not { } types)
                return;

            start.RegisterOperationAction(c => AnalyzeInvocation(c, types), OperationKind.Invocation);
            start.RegisterOperationAction(c => AnalyzeCreation(c, types), OperationKind.ObjectCreation);
            start.RegisterSymbolAction(c => AnalyzeField(c, types), SymbolKind.Field);
            start.RegisterOperationAction(c => AnalyzeLocalConstant(c, types), OperationKind.VariableDeclarator);
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, WaitTypes types)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (IsWait(invocation.TargetMethod, types))
            ReportTimeLiterals(context, invocation.Arguments, invocation.TargetMethod.Name, types);
    }

    private static void AnalyzeCreation(OperationAnalysisContext context, WaitTypes types)
    {
        var creation = (IObjectCreationOperation)context.Operation;
        if (SymbolEqualityComparer.Default.Equals(creation.Type, types.CancellationTokenSource))
            ReportTimeLiterals(context, creation.Arguments, "new CancellationTokenSource", types);
    }

    private static void AnalyzeField(SymbolAnalysisContext context, WaitTypes types)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (!field.IsImplicitlyDeclared && IsTimeoutNamedTime(field.Name, field.Type, types))
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.TestCode.TimeoutDeclaration, field.Locations[0], $"Timeout declaration: {field.Name}"));
    }

    private static void AnalyzeLocalConstant(OperationAnalysisContext context, WaitTypes types)
    {
        var local = ((IVariableDeclaratorOperation)context.Operation).Symbol;
        if (local.IsConst && IsTimeoutNamedTime(local.Name, local.Type, types))
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.TestCode.TimeoutDeclaration, local.Locations[0], $"Timeout declaration: {local.Name}"));
    }

    private static bool IsWait(IMethodSymbol method, WaitTypes types)
    {
        var type = method.ContainingType;
        return method.Name switch
        {
            "Delay" => SymbolEqualityComparer.Default.Equals(type, types.Task),
            "Sleep" => SymbolEqualityComparer.Default.Equals(type, types.Thread),
            "SpinUntil" => SymbolEqualityComparer.Default.Equals(type, types.SpinWait),
            "CancelAfter" => SymbolEqualityComparer.Default.Equals(type, types.CancellationTokenSource),
            var name when AnyReceiverWaits.Contains(name) => true,
            _ => TestSymbols.IsRenderWait(method),
        };
    }

    private static void ReportTimeLiterals(
        OperationAnalysisContext context, ImmutableArray<IArgumentOperation> arguments, string callee, WaitTypes types)
    {
        foreach (var argument in arguments)
        {
            if (argument.ArgumentKind != ArgumentKind.Explicit || !IsTimeParameter(argument.Parameter, types))
                continue;

            var value = WithoutConversions(argument.Value);
            if (IsTimeLiteral(value, types))
                context.ReportDiagnostic(Diagnostic.Create(
                    GovernanceRules.TestCode.TimeLiteralInWait, value.Syntax.GetLocation(), $"Literal time in {callee}: {value.Syntax}"));
        }
    }

    /// <summary><c>TimeSpan</c> (including <c>TimeSpan?</c>), or an <c>int</c> whose name contains millisecond (<c>millisecondsTimeout</c> / <c>millisecondsDelay</c>).</summary>
    private static bool IsTimeParameter(IParameterSymbol? parameter, WaitTypes types) =>
        parameter is not null &&
        (IsTimeSpan(parameter.Type, types) ||
         (parameter.Type.SpecialType == SpecialType.System_Int32 &&
          parameter.Name.IndexOf(MillisecondWord, StringComparison.OrdinalIgnoreCase) >= 0));

    /// <summary>Numeric literal, <c>TimeSpan.From…(…)</c>, <c>new TimeSpan(…)</c>. A name such as <c>Timeout.Infinite</c> is not a time written as a literal.</summary>
    private static bool IsTimeLiteral(IOperation value, WaitTypes types) =>
        value switch
        {
            ILiteralOperation literal => literal.Syntax.IsKind(SyntaxKind.NumericLiteralExpression),
            IInvocationOperation invocation =>
                SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, types.TimeSpan) &&
                invocation.TargetMethod.Name.StartsWith("From", StringComparison.Ordinal),
            IObjectCreationOperation creation => SymbolEqualityComparer.Default.Equals(creation.Type, types.TimeSpan),
            _ => false,
        };

    private static bool IsTimeoutNamedTime(string name, ITypeSymbol type, WaitTypes types) =>
        name.IndexOf(TimeoutWord, StringComparison.OrdinalIgnoreCase) >= 0 &&
        (IsTimeSpan(type, types) || WithoutNullable(type).SpecialType == SpecialType.System_Int32);

    private static bool IsTimeSpan(ITypeSymbol type, WaitTypes types) =>
        SymbolEqualityComparer.Default.Equals(WithoutNullable(type), types.TimeSpan);

    private static ITypeSymbol WithoutNullable(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    private static IOperation WithoutConversions(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
            operation = conversion.Operand;
        return operation;
    }

    private sealed class WaitTypes(
        INamedTypeSymbol timeSpan,
        INamedTypeSymbol task,
        INamedTypeSymbol thread,
        INamedTypeSymbol spinWait,
        INamedTypeSymbol cancellationTokenSource)
    {
        public INamedTypeSymbol TimeSpan { get; } = timeSpan;
        public INamedTypeSymbol Task { get; } = task;
        public INamedTypeSymbol Thread { get; } = thread;
        public INamedTypeSymbol SpinWait { get; } = spinWait;
        public INamedTypeSymbol CancellationTokenSource { get; } = cancellationTokenSource;

        public static WaitTypes? From(Compilation compilation) =>
            compilation.GetTypeByMetadataName("System.TimeSpan") is { } timeSpan &&
            compilation.GetTypeByMetadataName("System.Threading.Tasks.Task") is { } task &&
            compilation.GetTypeByMetadataName("System.Threading.Thread") is { } thread &&
            compilation.GetTypeByMetadataName("System.Threading.SpinWait") is { } spinWait &&
            compilation.GetTypeByMetadataName("System.Threading.CancellationTokenSource") is { } cancellationTokenSource
                ? new WaitTypes(timeSpan, task, thread, spinWait, cancellationTokenSource)
                : null;
    }
}
