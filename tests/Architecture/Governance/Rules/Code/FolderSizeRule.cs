using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>Rule that limits the number of <c>.cs</c> files placed directly in one folder (files in its subfolders count for the subfolder).</summary>
public static class FolderSizeRule
{
    /// <param name="files">Paths relative to the repository root, separated by <c>/</c>.</param>
    /// <param name="root">Folder whose inside is checked, ending with <c>/</c>.</param>
    public static RuleResult Scan(IEnumerable<string> files, string root, int maxFiles, RuleIdentity identity)
    {
        var sources = files.Where(file => file.StartsWith(root, StringComparison.Ordinal) && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
        ScanGuard.EnsureNotEmpty(sources.Count, $"Code to check for {identity.Id}");
        return RuleResults.From(identity, Find(sources, maxFiles));
    }

    /// <summary>Returns the folders over the limit (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(IEnumerable<string> sources, int maxFiles) =>
        [.. sources
            .GroupBy(file => file[..file.LastIndexOf('/')], StringComparer.Ordinal)
            .Where(folder => folder.Count() > maxFiles)
            .OrderBy(folder => folder.Key, StringComparer.Ordinal)
            .Select(folder => new RuleFinding(folder.Key, $"{folder.Count()} .cs files (limit {maxFiles})"))];
}
