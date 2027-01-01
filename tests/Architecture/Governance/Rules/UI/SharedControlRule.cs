using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;

/// <summary>
/// Rule that checks, in the Razor source, that small pressable parts (buttons, joined segments) are not made outside the shared parts.
/// A raw <c>&lt;button</c> is allowed only in the files of the exception table, and a joined segment (<c>ToolButtonShape.Segment</c>) is not used outside <c>SegmentedChoice</c>.
/// </summary>
/// <remarks>
/// Gate for keeping the shape in one place. If one button of an arbitrary shape gets in, the selected mark, the waiting-for-response form and the disabled form drift only there.
/// Generated code of Razor is outside the scope of the Analyzer, so it is checked as text (as with the CSS rules, reads the source before the artifacts).
/// </remarks>
public static class SharedControlRule
{
    private const string RawButton = "<button";
    private const string SegmentShape = "ToolButtonShape.Segment";

    /// <param name="sharedFolder">Folder of the shared parts (path relative to the repository root). It is not checked.</param>
    /// <param name="rawButtonAllowlist">Files where a raw <c>&lt;button</c> is allowed (path relative to the repository root), and the reasons.</param>
    public static RuleResult Scan(
        string repositoryRoot,
        IEnumerable<string> razorFiles,
        string sharedFolder,
        IReadOnlyDictionary<string, string> rawButtonAllowlist,
        RuleIdentity identity)
    {
        var files = razorFiles.OrderBy(path => path, StringComparer.Ordinal).ToList();
        ScanGuard.EnsureNotEmpty(files.Count, $"Components to check for {identity.Id}");

        var prefix = sharedFolder.TrimEnd('/') + "/";
        var findings = files
            .Select(path => Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/'))
            .Where(location => !location.StartsWith(prefix, StringComparison.Ordinal))
            .SelectMany(location => Find(File.ReadAllText(Path.Combine(repositoryRoot, location)), location, rawButtonAllowlist.ContainsKey(location)))
            .ToList();

        // A file that is in the exception table but no longer has a raw button must be removed from the table (so that no exception without a reason is left).
        findings.AddRange(rawButtonAllowlist.Keys
            .Where(location => !File.Exists(Path.Combine(repositoryRoot, location))
                || !File.ReadAllText(Path.Combine(repositoryRoot, location)).Contains(RawButton, StringComparison.Ordinal))
            .Select(location => new RuleFinding(location, "It is in the exception table but has no bare <button> (delete it from the table)")));

        return RuleResults.From(identity, findings);
    }

    /// <summary>Returns the violations of one component (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(string source, string location, bool allowsRawButton)
    {
        var findings = new List<RuleFinding>();
        if (!allowsRawButton && source.Contains(RawButton, StringComparison.Ordinal))
        {
            findings.Add(new RuleFinding(location, "It writes a bare <button> (use ToolButton, ToggleButton or IconButton)"));
        }

        if (source.Contains(SegmentShape, StringComparison.Ordinal))
        {
            findings.Add(new RuleFinding(location, "It arranges connected segments outside the shared Part (use SegmentedChoice)"));
        }

        return findings;
    }
}
