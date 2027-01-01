using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using RealtimeDebugger.Tests.Architecture.Analyzers.Comments;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.ExternalShape;

/// <summary>Docs of the fields and values of an External Shape: none missing (RTD1903), and a limit on the characters of each (RTD1904).</summary>
/// <remarks>
/// For a field of a positional record, checks the <c>&lt;param&gt;</c> of the type; for a property or an enum value, its own <c>&lt;summary&gt;</c>. A doc with only <c>&lt;see cref&gt;</c> also counts as written (the form where the meaning is written on the original type and pointed to).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ExternalShapeDocAnalyzer : DiagnosticAnalyzer
{
    private static readonly Regex Summary = new("<summary>(.*?)</summary>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.ExternalShape.MembersDocumented, GovernanceRules.ExternalShape.ShortMemberDocs);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsModuleCode(start.Compilation))
                start.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
        });
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (!ExternalShapes.IsMarked(type) || !ExternalShapes.IsDeclaredHere(type))
            return;

        var typeDocs = type.DeclaringSyntaxReferences.Select(reference => DocOf(reference.GetSyntax(context.CancellationToken))).ToList();
        var missing = new List<string>();
        foreach (var (name, location, doc) in Members(type, typeDocs, context))
        {
            if (doc == null || (CommentLengthAnalyzer.CountChars(doc) == 0 && doc.IndexOf("<see", StringComparison.Ordinal) < 0))
            {
                missing.Add(name);
                continue;
            }

            var length = CommentLengthAnalyzer.CountChars(doc);
            if (length > GovernanceRules.ExternalShape.MaxMemberDocChars)
                context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.ExternalShape.ShortMemberDocs, location,
                    $"The doc of {type.Name}.{name} has {length} characters (limit {GovernanceRules.ExternalShape.MaxMemberDocChars})"));
        }

        if (missing.Count > 0)
            context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.ExternalShape.MembersDocumented,
                type.Locations.FirstOrDefault(location => location.IsInSource) ?? Location.None,
                $"Fields or values of {type.Name} without a doc: {string.Join(", ", missing)}"));
    }

    /// <summary>Fields and values, and the content of their docs (null if there is none).</summary>
    private static IEnumerable<(string Name, Location Location, string? Doc)> Members(INamedTypeSymbol type, IReadOnlyList<string> typeDocs, SymbolAnalysisContext context)
    {
        if (type.TypeKind == TypeKind.Enum)
        {
            foreach (var field in type.GetMembers().OfType<IFieldSymbol>().Where(field => field.HasConstantValue))
                yield return (field.Name, field.Locations[0], SummaryOf(field, context));
            yield break;
        }

        foreach (var property in ExternalShapes.SerializedProperties(type))
        {
            var syntax = property.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(context.CancellationToken)).FirstOrDefault();
            var doc = syntax is ParameterSyntax
                ? typeDocs.Select(doc => ParamOf(doc, property.Name)).FirstOrDefault(found => found != null)
                : SummaryOf(property, context);
            yield return (property.Name, property.Locations.FirstOrDefault(location => location.IsInSource) ?? Location.None, doc);
        }
    }

    private static string? SummaryOf(ISymbol member, SymbolAnalysisContext context)
    {
        var syntax = member.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(context.CancellationToken)).FirstOrDefault();
        if (syntax == null)
            return null;

        var match = Summary.Match(DocOf(syntax is VariableDeclaratorSyntax ? syntax.Parent!.Parent! : syntax));
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? ParamOf(string doc, string name)
    {
        var match = Regex.Match(doc, "<param name=\"" + Regex.Escape(name) + "\">(.*?)</param>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Doc comment before the declaration (lines of <c>///</c>). Depending on the project settings, it becomes either structured trivia or a single-line comment, so it is read as text.</summary>
    private static string DocOf(SyntaxNode declaration) =>
        string.Concat(declaration.GetLeadingTrivia()
            .Select(trivia => trivia.ToFullString())
            .Where(text => text.TrimStart().StartsWith("///", StringComparison.Ordinal)))
            .Replace("///", string.Empty);
}
