using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Concurrency;

/// <summary>
/// Forbids <c>readonly object</c> lock fields in modules that can use <c>System.Threading.Lock</c> (RTD1103).
/// </summary>
/// <remarks>
/// Not applied to a Compilation without <c>System.Threading.Lock</c> (netstandard2.0 modules). Decided by whether the type exists, without keeping a list of TFM exceptions.
/// The sign of use as a lock is initialization with <c>new object()</c> / <c>new()</c>. Object references received from elsewhere are out of scope.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ObjectLockAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Concurrency.ObjectLock);

    public override void Initialize(AnalysisContext context)
    {
        // The C# of .razor (@code, expressions) becomes generated code, so generated code is read, and other generated code is excluded below
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation) ||
                start.Compilation.GetTypeByMetadataName("System.Threading.Lock") is null)
                return;

            start.RegisterSyntaxNodeAction(Analyze, SyntaxKind.FieldDeclaration);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        if (!GovernanceScope.IsWrittenByUs(context.Node.SyntaxTree))
            return;

        var field = (FieldDeclarationSyntax)context.Node;
        if (!field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword) ||
            context.SemanticModel.GetTypeInfo(field.Declaration.Type, context.CancellationToken).Type?.SpecialType != SpecialType.System_Object ||
            !field.Declaration.Variables.Any(variable =>
                variable.Initializer?.Value is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            GovernanceRules.Concurrency.ObjectLock,
            field.Declaration.GetLocation(),
            $"object lock field: {string.Join(", ", field.Declaration.Variables.Select(variable => variable.Identifier.ValueText))}"));
    }
}
