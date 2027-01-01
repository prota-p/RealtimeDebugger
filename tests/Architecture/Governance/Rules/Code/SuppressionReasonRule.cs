using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>
/// Rule that checks whether there is a comment giving the reason when a governance diagnostic (<c>RTD…</c>) is turned off with <c>#pragma warning disable</c>.
/// The reason is a <c>//</c> on the same line, or a <c>//</c> comment on the line just before. A place that is turned off becomes invisible to the Analyzer, so silencing without a reason is stopped.
/// </summary>
public static partial class SuppressionReasonRule
{
    public static RuleResult Scan(IReadOnlyList<(string Path, string Text)> sources, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(sources.Count, $"Code to check for {identity.Id}");
        return RuleResults.From(identity, Find(sources));
    }

    /// <summary>Returns <c>#pragma warning disable RTD…</c> without a reason (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(IReadOnlyList<(string Path, string Text)> sources)
    {
        var findings = new List<RuleFinding>();
        foreach (var (path, text) in sources)
        {
            var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
            for (var index = 0; index < lines.Length; index++)
            {
                var match = Disable().Match(lines[index]);
                if (!match.Success || HasReason(match.Groups["rest"].Value) || IsReasonComment(index > 0 ? lines[index - 1] : string.Empty))
                    continue;

                findings.Add(new RuleFinding($"{path}:{index + 1}", $"「{lines[index].Trim()}」"));
            }
        }

        return findings;
    }

    private static bool HasReason(string rest)
    {
        var comment = rest.IndexOf("//", StringComparison.Ordinal);
        return comment >= 0 && rest[(comment + 2)..].Trim().Length > 0;
    }

    private static bool IsReasonComment(string line)
    {
        var trimmed = line.Trim();
        return trimmed.StartsWith("//", StringComparison.Ordinal) && trimmed[2..].Trim().Length > 0;
    }

    [GeneratedRegex(@"^\s*#pragma\s+warning\s+disable\s+RTD\d+(?<rest>.*)$")]
    private static partial Regex Disable();
}
