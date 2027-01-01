using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>Shape and vocabulary of the backlog table (policy of the caller).</summary>
/// <param name="ToolingArea">Name of the area for the development process (tools, tests, CI, governance), held in addition to the product areas.</param>
public sealed record BacklogVocabulary(
    string ListPath,
    IReadOnlyList<string> Columns,
    IReadOnlyCollection<string> ProductAreas,
    IReadOnlyCollection<string> ProductKinds,
    string ToolingArea,
    IReadOnlyCollection<string> ToolingKinds);

/// <summary>
/// Rule that checks the shape, vocabulary and ids of the backlog table (tsv), and that the id of a link from a document to a row of the table (<c>[B012](backlog.tsv)</c>) exists.
/// </summary>
/// <remarks>The state is <c>未着手</c> / <c>見送り</c> / <c>起票済み</c>.</remarks>
public static partial class BacklogRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, BacklogVocabulary vocabulary, RuleIdentity identity)
    {
        var findings = Find(tree, documents, vocabulary, out var rowCount);
        ScanGuard.EnsureNotEmpty(rowCount, $"Backlog rows for {identity.Id}");
        return RuleResults.From(identity, findings);
    }

    /// <summary>Returns the violations (public for self-tests). <paramref name="rowCount"/> is the number of rows that could be read.</summary>
    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, BacklogVocabulary vocabulary, out int rowCount)
    {
        var findings = new List<RuleFinding>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        rowCount = 0;
        if (!tree.FileExists(vocabulary.ListPath))
        {
            findings.Add(new RuleFinding(vocabulary.ListPath, "The file does not exist"));
            return findings;
        }

        foreach (var (row, where) in TsvTable.Read(tree, vocabulary.ListPath, vocabulary.Columns, findings))
        {
            rowCount++;
            var id = row["id"];
            if (!IsId(id))
                findings.Add(new RuleFinding(where, $"The id \"{id}\" is not in the form Bnnn"));
            else if (!ids.Add(id))
                findings.Add(new RuleFinding(where, $"The id {id} is duplicated"));

            var (area, kind) = (row["領域"], row["種別"]);
            if (area == vocabulary.ToolingArea)
                CheckKind(area, kind, vocabulary.ToolingKinds, where, findings);
            else if (vocabulary.ProductAreas.Contains(area))
                CheckKind("a product area", kind, vocabulary.ProductKinds, where, findings);
            else
                findings.Add(new RuleFinding(where, $"The area \"{area}\" is not in the vocabulary"));

            if (row["題"].Trim().Length == 0)
                findings.Add(new RuleFinding(where, "The title is empty"));
            if (!IsState(row["状態"]))
                findings.Add(new RuleFinding(where, $"The state \"{row["状態"]}\" is none of {StateWords}"));
        }

        var listFile = RepositoryPath.FileNameOf(vocabulary.ListPath);
        foreach (var document in documents.Where(document => document.Kind != DocumentKind.Record))
        {
            var masked = MarkdownText.MaskCode(tree.Read(document.Path));
            foreach (Match reference in Reference().Matches(masked))
            {
                var id = reference.Groups[1].Value;
                if (reference.Groups[2].Value == listFile && !ids.Contains(id))
                    findings.Add(new RuleFinding($"{document.Path}:{MarkdownText.LineAt(masked, reference.Index)}",
                        $"{id} is not in the table (if it was completed and removed, delete or rewrite the text that points to it)"));
            }
        }

        return findings;
    }

    /// <summary>State words (public so that the checks on the side that adds a table use the same vocabulary).</summary>
    public const string StateWords = "未着手 / 起票済み / 見送り";

    public static bool IsId(string id) => Id().IsMatch(id);

    public static bool IsState(string state) => state is "未着手" or "起票済み" or "見送り";

    private static void CheckKind(string areaLabel, string kind, IReadOnlyCollection<string> kinds, string where, List<RuleFinding> findings)
    {
        if (!kinds.Contains(kind))
            findings.Add(new RuleFinding(where, $"The kind of {areaLabel} must be one of {string.Join('/', kinds)} (\"{kind}\")"));
    }

    [GeneratedRegex(@"^B\d{3}$")]
    private static partial Regex Id();

    [GeneratedRegex(@"\[(B\d{3})\]\((?:[^)\s]*/)?([\w\-]+\.tsv)\)")]
    private static partial Regex Reference();
}
