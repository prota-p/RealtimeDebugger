using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks that two documents do not each write that the other is the authority.
/// </summary>
/// <remarks>
/// From a sentence that names the authority (one sentence, delimited by 。), such as 「正は X」「X が正」「X が権威」, draws a direction to the document its link points to.
/// If A writes that B is the authority and B writes that A is, either neither has the text or both have different texts (AI silently takes one of them).
/// </remarks>
public static partial class AuthorityDirectionRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyList<DocumentException> exceptions,
        RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => document.Kind == DocumentKind.Current), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents), exceptions));
    }

    /// <summary>Pairs whose directions form a cycle (one, on the document whose name comes first). <see cref="DocumentViolation.Term"/> is the other document.</summary>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents)
    {
        var edges = new HashSet<(string From, string To)>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var directory = RepositoryPath.DirectoryOf(document.Path);
            foreach (var sentence in MarkdownText.MaskCode(tree.Read(document.Path)).Split(['。', '\n']))
            {
                if (!Authority().IsMatch(sentence))
                    continue;
                foreach (Match link in Link().Matches(sentence))
                {
                    var target = RepositoryPath.Combine(directory, link.Groups[1].Value.Split('#')[0]);
                    if (target is not null && target != document.Path && target.EndsWith(".md", StringComparison.Ordinal))
                        edges.Add((document.Path, target));
                }
            }
        }

        return [.. edges
            .Where(edge => string.CompareOrdinal(edge.From, edge.To) < 0 && edges.Contains((edge.To, edge.From)))
            .Select(edge => new DocumentViolation(edge.From, 0, edge.To, $"This document writes that {edge.To} is the authority, and {edge.To} writes that this document is"))];
    }

    /// <summary>Wordings that name the authority (「正しい」 and 「正常」 are not included).</summary>
    [GeneratedRegex(@"(が正(?![し常確])|正は|の正(?![し常確])|が権威|の権威)")]
    private static partial Regex Authority();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex Link();
}
