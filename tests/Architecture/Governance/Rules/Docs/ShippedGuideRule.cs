using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that keeps a document the debugger writes into the user's repository self-contained: its links and document「heading」 references point only to files in its own folder.
/// </summary>
/// <remarks>
/// The debugger copies the document into <c>.rtd/</c> of the user's repository, where the other documents of this repository do not exist, so such a reference is broken there.
/// Web links are allowed; a path written as code (<c>`src/...`</c>) is a name to search, not a reference, and is not looked at.
/// </remarks>
public static class ShippedGuideRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<string> shipped, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(shipped.Count(tree.FileExists), $"Shipped documents for {identity.Id}");
        return RuleResults.From(identity, shipped.SelectMany(path => Find(tree, path)).ToList());
    }

    /// <summary>Returns the references of one shipped document that leave its folder or point to a file that is not there (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, string path)
    {
        var text = tree.Read(path);
        var directory = RepositoryPath.DirectoryOf(path);
        var findings = new List<RuleFinding>();

        var masked = MarkdownText.MaskCode(text);
        foreach (Match link in DocumentReferenceRule.Link().Matches(masked))
        {
            var href = Uri.UnescapeDataString(link.Groups[1].Value);
            if (href.Contains("://", StringComparison.Ordinal) || href.StartsWith("mailto:", StringComparison.Ordinal))
                continue;
            if (!InsideFolder(tree, directory, href))
                findings.Add(new RuleFinding($"{path}:{MarkdownText.LineAt(masked, link.Index)}", $"The link {href} points outside {directory}/"));
        }

        var unquoted = MarkdownText.MaskCodeBlocksAndUnquote(text);
        foreach (Match reference in DocumentReferenceRule.HeadingReference().Matches(unquoted))
        {
            var href = reference.Groups[1].Success ? reference.Groups[1].Value : reference.Groups[2].Value;
            if (!InsideFolder(tree, directory, Uri.UnescapeDataString(href)))
                findings.Add(new RuleFinding($"{path}:{MarkdownText.LineAt(unquoted, reference.Index)}", $"{href}「{reference.Groups[3].Value}」 points outside {directory}/"));
        }

        return findings;
    }

    private static bool InsideFolder(DocumentTree tree, string directory, string href)
    {
        var target = RepositoryPath.Combine(directory, href);
        return target is not null && target.StartsWith(directory + "/", StringComparison.Ordinal) && tree.FileExists(target);
    }
}
