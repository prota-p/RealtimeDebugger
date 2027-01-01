using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks that words shown to readers (enum values of reasons and kinds) are written in code notation (<c>`invalidTick`</c>) somewhere in the chosen document.
/// </summary>
/// <remarks>
/// Checks only "whether it is somewhere in the document", and does not tie it to a heading or a position in a table (it does not break when the document is reorganized and paragraphs move.
/// It turns red if a word is dropped while moving). Which word is confirmed in which document is policy, so the caller passes it.
/// </remarks>
public static class DocumentVocabularyRule
{
    /// <param name="required">Words, and the document each word must be written in (path relative to the repository root).</param>
    public static RuleResult Scan(string repositoryRoot, IReadOnlyCollection<(string Term, string Document)> required, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(required.Count, $"Words to check for {identity.Id}");

        var findings = required
            .GroupBy(entry => entry.Document, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .SelectMany(group => Find(ReadDocument(repositoryRoot, group.Key), group.Key, group.Select(entry => entry.Term)))
            .ToList();

        return RuleResults.From(identity, findings);
    }

    /// <summary>Returns the words not written in one document (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(string documentText, string document, IEnumerable<string> terms) =>
        [.. terms
            .Distinct(StringComparer.Ordinal)
            .Where(term => !documentText.Contains($"`{term}`", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(term => new RuleFinding(document, $"`{term}` is not written"))];

    private static string ReadDocument(string repositoryRoot, string document)
    {
        var path = Path.Combine(repositoryRoot, document);
        // Reports a missing document separately from "all words are missing" (when the location changes, fix the pairs on the caller side).
        return File.Exists(path)
            ? File.ReadAllText(path)
            : throw new InvalidOperationException($"The document to check does not exist: {document} (if it was moved, fix the pairs of words and document)");
    }
}
