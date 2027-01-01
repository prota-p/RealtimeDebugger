using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Protocol;

/// <summary>Forbids the source of modules other than Protocol from naming types and namespaces of <c>Google.Protobuf</c> (RTD1301).</summary>
/// <remarks>
/// What is checked is "naming" (type names, namespace names, using). Types touched through a member of an allowed type (a message of Protocol),
/// such as <c>RepeatedField</c>, are not named, so they are out of scope. Assembly dependencies cannot be told apart from an indirect dependency through Protocol, so the source is checked.
/// Semantic analysis of every name node is expensive, so only identifiers spelled the same as a type or namespace name in <c>Google.Protobuf</c> are resolved.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ProtobufConfinementAnalyzer : DiagnosticAnalyzer
{
    private const string ForbiddenNamespace = "Google.Protobuf";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Protocol.ProtobufConfined);

    public override void Initialize(AnalysisContext context)
    {
        // The C# of .razor (@code, expressions) becomes generated code, so generated code is read, and other generated code is excluded below
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (!GovernanceScope.IsModuleCode(start.Compilation) ||
                start.Compilation.AssemblyName == GovernanceScope.ProtocolAssemblyName)
                return;

            var forbiddenNames = ForbiddenNames(start.Compilation);
            if (forbiddenNames.Count > 0)
                start.RegisterSyntaxNodeAction(c => Analyze(c, forbiddenNames), SyntaxKind.IdentifierName, SyntaxKind.GenericName);
        });
    }

    private static void Analyze(SyntaxNodeAnalysisContext context, ImmutableHashSet<string> forbiddenNames)
    {
        if (!GovernanceScope.IsWrittenByUs(context.Node.SyntaxTree))
            return;

        var name = (SimpleNameSyntax)context.Node;
        if (!forbiddenNames.Contains(name.Identifier.ValueText))
            return;

        var referenced = context.SemanticModel.GetSymbolInfo(name, context.CancellationToken).Symbol switch
        {
            INamedTypeSymbol type when type is not IErrorTypeSymbol && IsForbidden(type.ContainingNamespace) => type.Name,
            INamespaceSymbol ns when IsForbidden(ns) => ns.ToDisplayString(),
            _ => null,
        };

        if (referenced is not null)
            context.ReportDiagnostic(Diagnostic.Create(
                GovernanceRules.Protocol.ProtobufConfined, name.GetLocation(), $"Named type or namespace: {referenced}"));
    }

    /// <summary>Names of the namespaces and types under <c>Google.Protobuf</c> (those visible from the Compilation).</summary>
    private static ImmutableHashSet<string> ForbiddenNames(Compilation compilation)
    {
        var names = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        var root = compilation.GlobalNamespace.GetNamespaceMembers().FirstOrDefault(ns => ns.Name == "Google")
            ?.GetNamespaceMembers().FirstOrDefault(ns => ns.Name == "Protobuf");
        if (root is not null)
            Collect(root);
        return names.ToImmutable();

        void Collect(INamespaceSymbol ns)
        {
            names.Add(ns.Name);
            foreach (var type in AllTypes(ns.GetTypeMembers()))
                names.Add(type.Name);
            foreach (var child in ns.GetNamespaceMembers())
                Collect(child);
        }
    }

    private static IEnumerable<INamedTypeSymbol> AllTypes(IEnumerable<INamedTypeSymbol> types) =>
        types.SelectMany(type => new[] { type }.Concat(AllTypes(type.GetTypeMembers())));

    private static bool IsForbidden(INamespaceSymbol? ns) =>
        ns?.ToDisplayString().StartsWith(ForbiddenNamespace, StringComparison.Ordinal) == true;
}
