using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks, by identical sentences, that the same fact is not written in two documents (among the documents of the current rules).
/// </summary>
/// <remarks>
/// Sentences are delimited by 「。」 and line breaks, and compared after dropping code, link targets, Markdown symbols and whitespace. Short sentences (set phrases) are not counted.
/// Reworded duplicates cannot be picked up (they are picked up in periodic patrols). What is picked up is the form where a copied sentence stays as it is in two places.
/// </remarks>
public static partial class DuplicateSentenceRule
{
    /// <summary>Minimum number of characters of a compared sentence (after dropping). Shorter sentences are only overlaps of set phrases.</summary>
    public const int MinimumLength = 40;

    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyList<DocumentException> exceptions,
        RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => document.Kind == DocumentKind.Current), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents), exceptions));
    }

    /// <summary>All occurrences of the duplicated sentences. <see cref="DocumentViolation.Term"/> is the head of the sentence after dropping (the form written in the exception table).</summary>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents)
    {
        var sentences = new List<(string Document, int Line, string Key)>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var rows = MarkdownText.MaskCode(tree.Read(document.Path)).Split('\n');
            for (var index = 0; index < rows.Length; index++)
            {
                foreach (var sentence in rows[index].Split('。'))
                {
                    var key = Normalize(sentence);
                    if (key.Length >= MinimumLength)
                        sentences.Add((document.Path, index + 1, key));
                }
            }
        }

        return [.. sentences
            .GroupBy(sentence => sentence.Key, StringComparer.Ordinal)
            .Where(group => group.Select(sentence => sentence.Document).Distinct(StringComparer.Ordinal).Count() > 1)
            .SelectMany(group => group.Select(sentence => new DocumentViolation(sentence.Document, sentence.Line, Term(group.Key),
                $"The same sentence is also in {string.Join(", ", group.Select(other => other.Document).Where(other => other != sentence.Document).Distinct(StringComparer.Ordinal))} (\"{Term(group.Key)}…\")")))
            .OrderBy(violation => violation.Document, StringComparer.Ordinal)
            .ThenBy(violation => violation.Line)];
    }

    /// <summary>Form written in the exception table (first 30 characters of the sentence after dropping).</summary>
    public static string Term(string key) => key.Length <= 30 ? key : key[..30];

    public static string Normalize(string sentence) =>
        Noise().Replace(Reference().Replace(LinkTarget().Replace(sentence, "]"), string.Empty), string.Empty);

    [GeneratedRegex(@"\]\([^)]*\)")]
    private static partial Regex LinkTarget();

    [GeneratedRegex(@"[\s*_`#>|\-\[\]]")]
    private static partial Regex Noise();

    /// <summary>Reference to a document (a link after its target is dropped, or <c>x.md</c> with only the name. Together with the heading in 「」 that follows). Pointing to the same section is not duplication.</summary>
    [GeneratedRegex(@"(\[[^\]]*\]|[\w./-]+\.md)(「[^」]*」)?")]
    private static partial Regex Reference();
}
