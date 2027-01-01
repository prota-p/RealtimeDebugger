using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Recording;

/// <summary>Identifies entry points that leave a mark (the sink [MarkSink], and entry points that call it [LeavesMark]) and log calls. Shared by RTD1801 to 1803.</summary>
internal static class MarkPorts
{
    public static readonly string[] ScopeFolders =
    [
        "/src/Observation/Application/",
        "/src/Observation/Domain/",
        "/src/Instrumentation/Application/",
        "/src/Instrumentation/Domain/",
        "/src/UI/State/",
        "/src/Observation/Infrastructure/",
        "/src/Instrumentation/Infrastructure/",
    ];

    /// <summary>Syntax nodes that execute (excluding the content of functions made inside. Lambdas and local functions do not execute on the spot).</summary>
    public static IEnumerable<SyntaxNode> ExecutedNodes(SyntaxNode root) =>
        root.DescendantNodes(node => node == root || node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax));

    public static bool HasAttribute(ISymbol symbol, string attributeName) =>
        symbol.OriginalDefinition.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == attributeName);

    /// <summary>Whether this is a call to an entry point that leaves a mark (the sink, or an entry point that calls it).</summary>
    public static bool IsMarkPortCall(SyntaxNode node, SemanticModel model)
    {
        if (node is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax))
            return false;

        var symbol = model.GetSymbolInfo(node).Symbol;
        return symbol != null &&
               (HasAttribute(symbol, GovernanceRules.Recording.LeavesMarkAttributeName) ||
                HasAttribute(symbol, GovernanceRules.Recording.MarkSinkAttributeName));
    }

    /// <summary>Whether this is a log call of Microsoft.Extensions.Logging (extensions such as LogWarning, and ILogger.Log).</summary>
    public static bool IsLogCall(SyntaxNode node, SemanticModel model) =>
        node is InvocationExpressionSyntax &&
        model.GetSymbolInfo(node).Symbol is IMethodSymbol method &&
        method.ContainingType?.ContainingNamespace?.ToDisplayString() == "Microsoft.Extensions.Logging" &&
        method.ContainingType.Name is "LoggerExtensions" or "ILogger";
}
