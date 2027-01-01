using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace RealtimeDebugger.Tests.Architecture.Analyzers.Comments;

/// <summary>Length of one comment (RTD1702): the number of lines of a <c>//</c> block, and the number of characters of <c>&lt;summary&gt;</c> and <c>&lt;remarks&gt;</c>.</summary>
/// <remarks>
/// The limits are fixed values set by what a reader can take in. Move a long reason to a document, and leave the main point and the section name of the document in the comment.
/// Characters are counted without <c>///</c>, tags and whitespace (characters inside <c>&lt;c&gt;</c> are counted). Governance tests check <c>.razor</c>, <c>.css</c> and <c>.js</c> with the same limits.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CommentLengthAnalyzer : DiagnosticAnalyzer
{
    /// <summary>Limit on the number of lines of one <c>//</c> block. The governance tests (<c>.razor</c>, <c>.css</c>, <c>.js</c>) also use it.</summary>
    public const int MaxLineCommentLines = 4;

    public const int MaxSummaryChars = 400;

    public const int MaxRemarksChars = 800;

    private static readonly Regex Tag = new("<[^>]+>", RegexOptions.CultureInvariant);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        ImmutableArray.Create(GovernanceRules.Comments.ShortComments);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (GovernanceScope.IsModuleCode(start.Compilation) || GovernanceScope.IsTestCode(start.Compilation))
                start.RegisterSyntaxTreeAction(Analyze);
        });
    }

    private static void Analyze(SyntaxTreeAnalysisContext context)
    {
        var root = context.Tree.GetRoot(context.CancellationToken);
        var text = context.Tree.GetText(context.CancellationToken);

        // Groups single-line comments on consecutive lines. XML documentation (///) and ordinary // are grouped separately.
        // Depending on the project settings, XML documentation becomes either structured trivia or a single-line comment starting with ///, so it is read as text
        var block = new List<SyntaxTrivia>();
        var blockIsDoc = false;
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: false)
                     .Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia)))
        {
            var isDoc = trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || trivia.ToString().StartsWith("///", StringComparison.Ordinal);
            if (block.Count > 0 && (isDoc != blockIsDoc || LineOf(text, trivia) != EndLineOf(text, block[block.Count - 1]) + 1))
            {
                Report(context, block, blockIsDoc);
                block.Clear();
            }

            block.Add(trivia);
            blockIsDoc = isDoc;
        }

        Report(context, block, blockIsDoc);
    }

    private static void Report(SyntaxTreeAnalysisContext context, List<SyntaxTrivia> block, bool isDoc)
    {
        if (block.Count == 0)
            return;
        if (!isDoc)
        {
            if (block.Count > MaxLineCommentLines)
                context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.Comments.ShortComments, block[0].GetLocation(),
                    $"A block of // has {block.Count} lines (limit {MaxLineCommentLines})"));
            return;
        }

        var doc = string.Concat(block.Select(trivia => trivia.ToFullString() + "\n"));
        foreach (Match element in DocElement.Matches(doc))
        {
            var name = element.Groups[1].Value;
            var limit = name == "summary" ? MaxSummaryChars : MaxRemarksChars;
            var length = CountChars(element.Groups[2].Value);
            if (length > limit)
                context.ReportDiagnostic(Diagnostic.Create(GovernanceRules.Comments.ShortComments, block[0].GetLocation(),
                    $"<{name}> has {length} characters (limit {limit})"));
        }
    }

    private static readonly Regex DocElement = new("<(summary|remarks)>(.*?)</\\1>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static int EndLineOf(SourceText text, SyntaxTrivia trivia) => text.Lines.GetLineFromPosition(trivia.Span.End).LineNumber;

    /// <summary>Number of characters without whitespace, <c>///</c> and tags.</summary>
    public static int CountChars(string content) =>
        Tag.Replace(content.Replace("///", string.Empty), string.Empty).Count(character => !char.IsWhiteSpace(character));

    private static int LineOf(SourceText text, SyntaxTrivia trivia) => text.Lines.GetLineFromPosition(trivia.SpanStart).LineNumber;
}
