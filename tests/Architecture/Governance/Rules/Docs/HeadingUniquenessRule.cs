using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks that headings are unique (documents of the current rules). Headings of all levels are compared by exact match of the text.
/// </summary>
/// <remarks>
/// Within one document, headings are unique in every document (so that "section &gt; subsection" references and grep are not ambiguous).
/// Uniqueness between documents is checked only under <c>docs/</c>. Where product facts are laid out, two of the same heading make grep ambiguous and are a sign that the same topic is written twice.
/// READMEs of tools and tests are referred to with the document name, so 「書き方」 and 「構成」 are allowed across READMEs.
/// </remarks>
public static class HeadingUniquenessRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, string sharedFolder,
        IReadOnlyList<DocumentException> exceptions, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => document.Kind == DocumentKind.Current), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents, sharedFolder), exceptions));
    }

    /// <summary>Returns all occurrences of the duplicated headings (public for self-tests).</summary>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, string sharedFolder)
    {
        var headings = documents
            .Where(document => document.Kind == DocumentKind.Current)
            .SelectMany(document => MarkdownText.Headings(tree.Read(document.Path)).Select(heading => (document.Path, Heading: heading)))
            .ToList();

        var violations = new List<DocumentViolation>();
        foreach (var group in headings.GroupBy(entry => entry.Heading.Title, StringComparer.Ordinal))
        {
            foreach (var entry in group)
            {
                var sameDocument = group.Where(other => other.Path == entry.Path).ToList();
                var otherDocuments = entry.Path.StartsWith(sharedFolder + "/", StringComparison.Ordinal)
                    ? group.Where(other => other.Path != entry.Path && other.Path.StartsWith(sharedFolder + "/", StringComparison.Ordinal))
                        .Select(other => other.Path).Distinct(StringComparer.Ordinal).ToList()
                    : [];
                if (sameDocument.Count > 1)
                    violations.Add(new DocumentViolation(entry.Path, entry.Heading.Line, entry.Heading.Title,
                        $"The heading \"{entry.Heading.Title}\" appears {sameDocument.Count} times in this document (line {string.Join(", ", sameDocument.Select(other => other.Heading.Line))})"));
                if (otherDocuments.Count > 0)
                    violations.Add(new DocumentViolation(entry.Path, entry.Heading.Line, entry.Heading.Title,
                        $"The heading \"{entry.Heading.Title}\" is also in {string.Join(", ", otherDocuments)}"));
            }
        }

        return [.. violations.OrderBy(violation => violation.Document, StringComparer.Ordinal).ThenBy(violation => violation.Line)];
    }
}
