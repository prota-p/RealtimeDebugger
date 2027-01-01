using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

/// <summary>Limits of a readable size (lines of one document, characters of one line outside tables, characters of one table cell).</summary>
public sealed record DocumentSizeLimits(int Lines, int LineChars, int CellChars);

public enum DocumentSizeMeasure
{
    Lines,

    /// <summary>Number of lines outside tables that exceed the limit.</summary>
    LongLines,

    /// <summary>Number of table cells that exceed the limit.</summary>
    LongCells,
}

/// <summary>Allows the current value that exceeds the limit (only ever decreases). Red both when it goes above and when it goes below the value; when it goes below, the value must be lowered.</summary>
public sealed record DocumentSizeAllowance(string Document, DocumentSizeMeasure Measure, int Allowed, string Reason);

/// <summary>
/// Rule that checks whether the documents of the current rules fit in a size that can be read in one go.
/// </summary>
/// <remarks>
/// The limits are set by what the reader can take in (context of AI, attention of humans), so they are one value per language, not a budget per document.
/// Characters are counted without code blocks, and link targets (inside <c>](…)</c>) are not counted.
/// </remarks>
public static partial class DocumentSizeRule
{
    public static RuleResult Scan(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, Func<string, DocumentSizeLimits> limitsOf,
        IReadOnlyList<DocumentSizeAllowance> allowances, RuleIdentity identity)
    {
        ScanGuard.EnsureNotEmpty(documents.Count(document => document.Kind == DocumentKind.Current), $"Documents to check for {identity.Id}");
        return RuleResults.From(identity, Find(tree, documents, limitsOf, allowances));
    }

    public static IReadOnlyList<RuleFinding> Find(DocumentTree tree, IReadOnlyList<DocumentEntry> documents, Func<string, DocumentSizeLimits> limitsOf,
        IReadOnlyList<DocumentSizeAllowance> allowances)
    {
        var findings = new List<RuleFinding>();
        var used = new HashSet<DocumentSizeAllowance>();
        foreach (var document in documents.Where(document => document.Kind == DocumentKind.Current))
        {
            var limits = limitsOf(document.Path);
            var measured = Measure(tree.Read(document.Path), limits);
            foreach (var (measure, value, over, describe) in new[]
                     {
                         (DocumentSizeMeasure.Lines, measured.Lines, measured.Lines > limits.Lines, $"{measured.Lines} lines (limit {limits.Lines})"),
                         (DocumentSizeMeasure.LongLines, measured.LongLines.Count, measured.LongLines.Count > 0,
                             $"Lines over {limits.LineChars} characters: {measured.LongLines.Count} ({Lines(measured.LongLines)})"),
                         (DocumentSizeMeasure.LongCells, measured.LongCells.Count, measured.LongCells.Count > 0,
                             $"Table cells over {limits.CellChars} characters: {measured.LongCells.Count} ({Lines(measured.LongCells)})"),
                     })
            {
                var allowance = allowances.FirstOrDefault(entry => entry.Document == document.Path && entry.Measure == measure);
                if (allowance is not null)
                    used.Add(allowance);
                if (!over)
                    continue;
                if (allowance is null)
                    findings.Add(new RuleFinding(document.Path, describe));
                else if (value > allowance.Allowed)
                    findings.Add(new RuleFinding(document.Path, $"{describe}. It increased from the current value {allowance.Allowed}"));
                else if (value < allowance.Allowed)
                    findings.Add(new RuleFinding(document.Path, $"{describe}. It decreased, so lower the value of the exception from {allowance.Allowed} to {value}"));
            }
        }

        foreach (var allowance in allowances)
        {
            if (!used.Contains(allowance))
                findings.Add(new RuleFinding(allowance.Document, $"The document of the exception ({allowance.Measure}) does not exist. Delete it from the exception table"));
            else if (!IsOver(tree, allowance, limitsOf(allowance.Document)))
                findings.Add(new RuleFinding(allowance.Document, $"The exception ({allowance.Measure}) is now within the limit. Delete it from the exception table"));
            if (string.IsNullOrWhiteSpace(allowance.Reason))
                findings.Add(new RuleFinding(allowance.Document, $"The exception ({allowance.Measure}) has no reason"));
        }

        return findings;
    }

    /// <summary>Size of a document. Lines start at 1.</summary>
    public sealed record Measured(int Lines, IReadOnlyList<int> LongLines, IReadOnlyList<int> LongCells);

    public static Measured Measure(string text, DocumentSizeLimits limits)
    {
        var rows = text.TrimEnd('\r', '\n').Split('\n');
        var longLines = new List<int>();
        var longCells = new List<int>();
        var inCode = false;
        for (var index = 0; index < rows.Length; index++)
        {
            var row = rows[index].TrimEnd('\r');
            if (row.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }

            if (inCode)
                continue;
            var visible = LinkTarget().Replace(row, "]");
            if (visible.TrimStart().StartsWith('|'))
            {
                longCells.AddRange(visible.Split('|').Where(cell => cell.Trim().Length > limits.CellChars).Select(_ => index + 1));
            }
            else if (visible.Trim().Length > limits.LineChars)
            {
                longLines.Add(index + 1);
            }
        }

        return new Measured(rows.Length, longLines, longCells);
    }

    private static bool IsOver(DocumentTree tree, DocumentSizeAllowance allowance, DocumentSizeLimits limits)
    {
        var measured = Measure(tree.Read(allowance.Document), limits);
        return allowance.Measure switch
        {
            DocumentSizeMeasure.Lines => measured.Lines > limits.Lines,
            DocumentSizeMeasure.LongLines => measured.LongLines.Count > 0,
            _ => measured.LongCells.Count > 0,
        };
    }

    private static string Lines(IReadOnlyList<int> lines) =>
        "line " + string.Join(", ", lines.Distinct().Take(5)) + (lines.Distinct().Count() > 5 ? " and more" : string.Empty);

    [GeneratedRegex(@"\]\([^)]*\)")]
    private static partial Regex LinkTarget();
}
