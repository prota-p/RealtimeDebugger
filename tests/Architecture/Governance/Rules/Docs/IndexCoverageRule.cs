using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks whether all the documents of the current rules under the folders can be reached from the index at the entrance.
/// </summary>
/// <remarks>
/// A document is taken to be reachable if a link of the index points to the document itself or to a folder above it (a folder whose topics belong together, such as <c>internals/</c>, may be pointed to with one line).
/// Whether the targets of the index exist is checked by the link check (<c>Arch.Docs.ReferencesResolve</c>).
/// </remarks>
public static partial class IndexCoverageRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, string indexPath,
        IReadOnlyList<string> coveredFolders, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => document.Kind == DocumentKind.Current), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, indexPath, coveredFolders));
    }

    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, string indexPath,
        IReadOnlyList<string> coveredFolders)
    {
        var targets = LinkTargets(tree, indexPath);
        return [.. documents
            .Where(document => document.Kind == DocumentKind.Current)
            .Where(document => coveredFolders.Any(folder => document.Path.StartsWith(folder + "/", StringComparison.Ordinal)))
            .Where(document => !targets.Contains(document.Path)
                && !targets.Any(target => document.Path.StartsWith(target + "/", StringComparison.Ordinal)))
            .Select(document => new RuleFinding(document.Path, $"It is not reachable from the index in {indexPath}"))];
    }

    /// <summary>Paths from the root that the links of a document point to (a folder without the trailing <c>/</c>; web links are left out).</summary>
    public static IReadOnlySet<string> LinkTargets(DocumentTree tree, string path) =>
        Link().Matches(MarkdownText.MaskCode(tree.Read(path)))
            .Select(match => match.Groups[1].Value.Split('#')[0])
            .Where(target => target.Length > 0 && !target.Contains("://", StringComparison.Ordinal))
            .Select(target => RepositoryPath.Combine(RepositoryPath.DirectoryOf(path), target))
            .OfType<string>()
            .Select(target => target.TrimEnd('/'))
            .ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex Link();
}
