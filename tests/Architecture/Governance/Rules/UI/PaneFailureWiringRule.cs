using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.UI;

/// <summary>
/// Rule that checks, in the Razor source, the wiring that brings failures of drawing and evaluation of a pane to the boundary that catches them.
/// A pane shown on the screen passes <c>DispatchExceptionAsync</c> to <c>RenderScheduler</c> (that pane is replaced with the notice bar "could not draw").
/// An invisible pane wraps its evaluation in <c>FocusPolicyGuard.Run</c> and does not use <c>DispatchExceptionAsync</c> (it is outside the boundary, and passing it brings down the whole connection).
/// </summary>
/// <remarks>
/// Forgetting to pass it normally causes nothing, and only on a failure does it go back to "appears only in the log", so it is stopped when the pane is made.
/// Generated code of Razor is outside the scope of the Analyzer, so it is checked as text (as with the CSS rules, reads the source before the artifacts).
/// </remarks>
public static class PaneFailureWiringRule
{
    private const string SchedulerConstruction = "new RenderScheduler(";
    private const string DispatchToBoundary = "DispatchExceptionAsync";
    private const string PolicyGuard = "FocusPolicyGuard.Run(";

    /// <param name="policyFolder">Folder of the invisible panes (path relative to the repository root).</param>
    public static RuleResult Scan(string repositoryRoot, IEnumerable<string> razorFiles, string policyFolder, RuleIdentity identity)
    {
        var files = razorFiles.OrderBy(path => path, StringComparer.Ordinal).ToList();
        ScanGuard.EnsureNotEmpty(files.Count, $"Components to check for {identity.Id}");

        var findings = files
            .SelectMany(path =>
            {
                var location = Path.GetRelativePath(repositoryRoot, path).Replace('\\', '/');
                return Find(File.ReadAllText(path), location, isPolicy: location.StartsWith(policyFolder.TrimEnd('/') + "/", StringComparison.Ordinal));
            })
            .ToList();

        return RuleResults.From(identity, findings);
    }

    /// <summary>Returns the violations of one component (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(string source, string location, bool isPolicy)
    {
        if (isPolicy)
        {
            var findings = new List<RuleFinding>();
            if (!source.Contains(PolicyGuard, StringComparison.Ordinal))
            {
                findings.Add(new RuleFinding(location, "The evaluation of an invisible Pane is not wrapped in FocusPolicyGuard.Run"));
            }

            if (source.Contains(DispatchToBoundary, StringComparison.Ordinal))
            {
                findings.Add(new RuleFinding(location, "An invisible Pane uses DispatchExceptionAsync (it is outside the error boundary, so the whole connection goes down)"));
            }

            return findings;
        }

        return [.. Constructions(source)
            .Where(arguments => !arguments.Contains(DispatchToBoundary, StringComparison.Ordinal))
            .Select(_ => new RuleFinding(location, "DispatchExceptionAsync is not passed to RenderScheduler (a failure of a re-render is left in the log only)"))];
    }

    /// <summary>Sequence of arguments from <c>new RenderScheduler(</c> to the end of the statement (<c>;</c>).</summary>
    private static IEnumerable<string> Constructions(string source)
    {
        var start = source.IndexOf(SchedulerConstruction, StringComparison.Ordinal);
        while (start >= 0)
        {
            var end = source.IndexOf(';', start);
            yield return end < 0 ? source[start..] : source[start..end];
            start = source.IndexOf(SchedulerConstruction, start + SchedulerConstruction.Length, StringComparison.Ordinal);
        }
    }
}
