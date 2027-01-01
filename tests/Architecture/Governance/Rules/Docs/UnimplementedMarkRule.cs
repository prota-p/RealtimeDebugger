using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>
/// Rule that checks whether 「未実装」 (not implemented) in the documents of the current rules is written in the form with an existing backlog id (<c>未実装: B123</c>).
/// </summary>
/// <remarks>
/// Authority documents write only the current implementation, and only what cannot be done now is written with an id. When a row is closed (disappears), the mark becomes stale,
/// so an id that is not in the list is red, to prompt a rewrite. A forgotten mark (a lie that writes something not implemented in the present tense) cannot be picked up by a machine.
/// The inside of code (examples of how to write) is not checked.
/// </remarks>
public static partial class UnimplementedMarkRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlySet<string> backlogIds,
        IReadOnlyList<DocumentException> exceptions, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(backlogIds.Count, $"Backlog ids for {identity.Id}");
        return RuleResults.From(identity, DocumentExceptions.Apply(Find(tree, documents, backlogIds), exceptions));
    }

    /// <summary><see cref="DocumentViolation.Term"/> is the text of the mark (「未実装」 for one without an id).</summary>
    public static IReadOnlyList<DocumentViolation> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, IReadOnlySet<string> backlogIds)
    {
        var violations = new List<DocumentViolation>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var rows = MarkdownText.MaskCode(tree.Read(document.Path)).Split('\n');
            for (var index = 0; index < rows.Length; index++)
            {
                foreach (Match word in Word().Matches(rows[index]))
                {
                    var mark = Mark().Match(rows[index], word.Index);
                    if (!mark.Success || mark.Index != word.Index)
                        violations.Add(new DocumentViolation(document.Path, index + 1, "未実装",
                            "「未実装」 has no id. For something that cannot be done now, attach the backlog id in the form（未実装: B123）; for an idea, move it to the backlog"));
                    else if (!backlogIds.Contains(mark.Groups[1].Value))
                        violations.Add(new DocumentViolation(document.Path, index + 1, mark.Groups[1].Value,
                            $"{mark.Groups[1].Value} in the mark「未実装」 is not in the backlog (if it is done, rewrite the text to the current form; if it was moved, fix the id)"));
                }
            }
        }

        return violations;
    }

    [GeneratedRegex("未実装")]
    private static partial Regex Word();

    [GeneratedRegex(@"\G未実装[:：]\s*\[?(B\d{3})")]
    private static partial Regex Mark();
}
