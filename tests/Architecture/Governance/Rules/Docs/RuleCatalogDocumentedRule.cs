using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that matches the permanent IDs of the governance rules (<c>Arch.{area}.{rule}</c>) and the documents of the current rules against each other in both directions.
/// </summary>
/// <remarks>
/// The ID of a rule is written on the document line that states it. Searching for the ID in the red message gets to the text of the rule,
/// and a person who reads the document learns from the ID which rules a machine checks. When a rule is removed, its ID in the document is also removed (the reverse direction is also red).
/// </remarks>
public static partial class RuleCatalogDocumentedRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> ruleIds, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(ruleIds.Count, $"Rule IDs for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, ruleIds));
    }

    /// <summary>Returns rule IDs that are not in the documents, and IDs in the documents that have no rule (public for self-tests).</summary>
    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlyCollection<string> ruleIds)
    {
        var known = ruleIds.ToHashSet(StringComparer.Ordinal);
        var written = new HashSet<string>(StringComparer.Ordinal);
        var findings = new List<RuleFinding>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var text = tree.Read(document.Path);
            foreach (Match id in RuleId().Matches(text))
            {
                written.Add(id.Value);
                if (!known.Contains(id.Value))
                    findings.Add(new RuleFinding($"{document.Path}:{MarkdownText.LineAt(text, id.Index)}",
                        $"There is no rule `{id.Value}`. If the rule was deleted, also delete the ID in the document; if it was renamed, change it to the new ID"));
            }
        }

        findings.AddRange(known
            .Where(id => !written.Contains(id))
            .Order(StringComparer.Ordinal)
            .Select(id => new RuleFinding(id, "It is not written in any document of the current rules. Write the ID on the line that states the rule")));
        return findings;
    }

    [GeneratedRegex(@"(?<![A-Za-z0-9_.])Arch\.[A-Za-z]+\.[A-Za-z]+(?![A-Za-z0-9_])")]
    private static partial Regex RuleId();
}
