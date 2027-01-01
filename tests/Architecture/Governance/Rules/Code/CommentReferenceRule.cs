using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>
/// Rule that checks that a reference from code (<c>.cs</c>, <c>.razor</c>, <c>.css</c>, <c>.js</c>) to a document, <c>x.md「見出し」</c>, points to a document and heading that exist.
/// </summary>
/// <remarks>
/// Checks the whole text without separating comments and strings (the form of a reference does not appear in code expressions). A document name is looked up by its path from the root, or by a file name unique among the documents of the current rules
/// (because it is looked up by name, code need not be rewritten when a document moves). Headings are matched as in document references (prefix match; "section &gt; subsection" is parent and child).
/// </remarks>
public static partial class CommentReferenceRule
{
    public static readonly string[] SourceExtensions = [".cs", ".razor", ".css", ".js"];

    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyList<string> files, RuleIdentity identity)
    {
        var sources = Sources(files);
        ScanGuard.EnsureNotEmpty(sources.Count, $"Code to check for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, sources));
    }

    /// <summary>Returns the broken references to documents in code (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyList<string> sources)
    {
        var resolver = new DocumentNameResolver(tree, documents);
        var headingCache = new Dictionary<string, IReadOnlyList<MarkdownHeading>>(StringComparer.Ordinal);
        var findings = new List<RuleFinding>();
        foreach (var source in sources)
        {
            var text = tree.Read(source);
            foreach (Match reference in Reference().Matches(text))
            {
                var name = reference.Groups[1].Value;
                // Code in a heading (`data-*`) is compared without its backquotes (headings of documents are also read without them)
                var title = reference.Groups[2].Value.Replace("`", string.Empty);
                var location = $"{source}:{MarkdownText.LineAt(text, reference.Index)}";
                var resolved = resolver.Resolve(RepositoryPath.DirectoryOf(source), name);
                if (resolved.Problem is not null || resolved.Path is null)
                {
                    findings.Add(new RuleFinding(location, $"{name}「{title}」: {resolved.Problem ?? "The document does not exist"}"));
                    continue;
                }

                if (!headingCache.TryGetValue(resolved.Path, out var headings))
                    headingCache[resolved.Path] = headings = MarkdownText.Headings(tree.Read(resolved.Path));
                if (!MarkdownText.HeadingExists(headings, title))
                    findings.Add(new RuleFinding(location, $"{name}「{title}」: {resolved.Path} does not have that heading"));
            }
        }

        return findings;
    }

    public static IReadOnlyList<string> Sources(IEnumerable<string> files) =>
        [.. files.Where(file => SourceExtensions.Any(extension => file.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))];

    [GeneratedRegex(@"(?<![\w/.\-])([\w\-./]*[\w\-]+\.md)「([^」]+)」")]
    private static partial Regex Reference();
}
