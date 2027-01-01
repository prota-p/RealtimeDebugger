using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks that relative links in documents, and references by document name and heading, point to documents and headings that exist (all documents except records).
/// </summary>
/// <remarks>
/// A reference is written in 3 ways: <c>[x.md](path)「見出し」</c>, with only the file name, <c>x.md「節 &gt; 小節」</c>,
/// and as a link with an anchor, <c>[Heading](path#heading)</c> (the form of the English documents).
/// One with only the file name is looked up from the folder of the document it is written in, and if it is not there, to the one with a unique name among the documents of the current rules
/// (no rewriting is needed when a document moves. When it matches 2, it must be written as a path).
/// One that points outside the repository (a neighboring repository, a path on this PC) is also red, because readers cannot follow it once this is published
/// (steps only for this PC go in <c>AGENTS.local.md</c>, outside git).
/// </remarks>
public static partial class DocumentReferenceRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, RuleIdentity identity, bool checkAnchors = true)
    {
        var examined = documents.Where(document => document.Kind != DocumentKind.Record).ToList();
        ScanGuard.EnsureNotEmpty(examined.Count, $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, checkAnchors));
    }

    /// <summary>Returns the broken links and heading references of documents except records (public for self-tests).</summary>
    /// <param name="checkAnchors">False for documents kept as history, whose anchors are not maintained when a heading changes.</param>
    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, bool checkAnchors = true)
    {
        var resolver = new DocumentNameResolver(tree, documents);
        var headingCache = new Dictionary<string, IReadOnlyList<MarkdownHeading>>(StringComparer.Ordinal);
        var findings = new List<RuleFinding>();
        foreach (var document in documents.Where(document => document.Kind != DocumentKind.Record))
        {
            var text = tree.Read(document.Path);
            var directory = RepositoryPath.DirectoryOf(document.Path);

            var masked = MarkdownText.MaskCode(text);
            foreach (Match link in Link().Matches(masked))
            {
                var href = Uri.UnescapeDataString(link.Groups[1].Value);
                if (href.Contains("://", StringComparison.Ordinal) || href.StartsWith("mailto:", StringComparison.Ordinal))
                    continue;
                var target = href.Length == 0 ? document.Path : RepositoryPath.Combine(directory, href);
                var location = $"{document.Path}:{MarkdownText.LineAt(masked, link.Index)}";
                if (target is null)
                    findings.Add(new RuleFinding(location, $"The link target {href} points outside the repository"));
                else if (!tree.Exists(target))
                    findings.Add(new RuleFinding(location, $"The link target {href} does not exist"));
                else if (checkAnchors && link.Groups[2].Length > 1 && target.EndsWith(".md", StringComparison.Ordinal) && tree.FileExists(target))
                {
                    var anchor = Uri.UnescapeDataString(link.Groups[2].Value[1..]);
                    if (!headingCache.TryGetValue(target, out var headings))
                        headingCache[target] = headings = MarkdownText.Headings(tree.Read(target));
                    if (!headings.Any(heading => MarkdownText.AnchorOf(heading.Title) == anchor))
                        findings.Add(new RuleFinding(location, $"The link {href}#{anchor}: {target} has no heading with that anchor"));
                }
            }

            var unquoted = MarkdownText.MaskCodeBlocksAndUnquote(text);
            foreach (Match reference in HeadingReference().Matches(unquoted))
            {
                var linked = reference.Groups[1].Success;
                var href = linked ? reference.Groups[1].Value : reference.Groups[2].Value;
                var title = reference.Groups[3].Value;
                var location = $"{document.Path}:{MarkdownText.LineAt(unquoted, reference.Index)}";

                var resolved = linked ? Linked(tree, directory, href) : resolver.Resolve(directory, href);
                if (resolved.Problem is not null)
                {
                    findings.Add(new RuleFinding(location, $"{href}「{title}」: {resolved.Problem}"));
                    continue;
                }

                if (resolved.Path is null)
                    continue;
                if (!headingCache.TryGetValue(resolved.Path, out var headings))
                    headingCache[resolved.Path] = headings = MarkdownText.Headings(tree.Read(resolved.Path));
                if (!MarkdownText.HeadingExists(headings, title))
                    findings.Add(new RuleFinding(location, $"{href}「{title}」: {resolved.Path} does not have that heading"));
            }
        }

        return findings;
    }

    private static Resolution Linked(DocumentTree tree, string directory, string href)
    {
        var target = RepositoryPath.Combine(directory, Uri.UnescapeDataString(href));
        // The link check reports a missing link target and one that points outside the root
        return target is not null && tree.FileExists(target) ? new Resolution(target, null) : new Resolution(null, null);
    }

    [GeneratedRegex(@"\]\(([^)\s#]*)(#[^)]*)?\)")]
    internal static partial Regex Link();

    [GeneratedRegex(@"(?:\]\(([^)\s#]+)\)|(?<![\w/.\-])([\w\-./]*[\w\-]+\.md))「([^」]+)」")]
    internal static partial Regex HeadingReference();
}

/// <summary>Result of resolving a reference. If <paramref name="Path"/> is null and <paramref name="Problem"/> is also null, the reference is not checked.</summary>
public sealed record Resolution(string? Path, string? Problem);

/// <summary>Looks up references to documents written with only the file name (shared by references in documents and in code comments).</summary>
public sealed class DocumentNameResolver(DocumentTree tree, IReadOnlyList<DocumentEntry> documents)
{
    private readonly ILookup<string, string> _currentByName = documents
        .Where(document => document.Kind == DocumentKind.Current)
        .ToLookup(document => RepositoryPath.FileNameOf(document.Path), document => document.Path, StringComparer.Ordinal);

    private readonly IReadOnlyList<string> _currentPaths =
        [.. documents.Where(document => document.Kind == DocumentKind.Current).Select(document => document.Path)];

    /// <summary>
    /// Looks up from the folder it is written in; for a path (<c>.rtd/SKILL.md</c>), from the root, and if it is not in the root, to the document of the current rules that ends with that path (<c>ui/problems.md</c>).
    /// For only a file name, looks up to a unique name among the documents of the current rules.
    /// </summary>
    public Resolution Resolve(string directory, string name)
    {
        var sibling = RepositoryPath.Combine(directory, name);
        if (sibling is null)
            return new Resolution(null, "It points outside the repository");
        if (tree.FileExists(sibling))
            return new Resolution(sibling, null);
        if (name.Contains('/'))
        {
            var fromRoot = RepositoryPath.Combine(string.Empty, name);
            if (fromRoot is not null && tree.FileExists(fromRoot))
                return new Resolution(fromRoot, null);
            var ending = _currentPaths.Where(path => path.EndsWith("/" + name, StringComparison.Ordinal)).ToList();
            return ending.Count switch
            {
                1 => new Resolution(ending[0], null),
                0 => new Resolution(null, "No document has that path"),
                _ => new Resolution(null, $"{ending.Count} documents end with that path ({string.Join(", ", ending)}). Write a longer path"),
            };
        }

        var candidates = _currentByName[RepositoryPath.FileNameOf(name)].ToList();
        return candidates.Count switch
        {
            1 => new Resolution(candidates[0], null),
            0 => new Resolution(null, "No document has that name"),
            _ => new Resolution(null, $"{candidates.Count} documents have that name ({string.Join(", ", candidates)}). Write the path"),
        };
    }
}
