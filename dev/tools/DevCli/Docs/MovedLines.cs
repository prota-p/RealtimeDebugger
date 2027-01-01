using System.Text.RegularExpressions;

namespace RealtimeDebugger.DevCli.Docs;

/// <summary>Location of one line of a document (path and 1-based line number) and its original text.</summary>
public sealed record DocumentLine(string Path, int Line, string Text);

/// <summary>Result of matching the document sets of two versions by line counts.</summary>
/// <param name="Removed">Lines that are in the earlier version and whose count decreased in the later version.</param>
/// <param name="Added">Lines whose count increased in the later version.</param>
/// <param name="Kept">Number of lines that are in both (including lines that were only moved).</param>
public sealed record MovedLinesReport(IReadOnlyList<DocumentLine> Removed, IReadOnlyList<DocumentLine> Added, int Kept);

/// <summary>
/// Picks up only the lines whose text changed when sections of a document were copied to other documents.
/// </summary>
/// <remarks>
/// For each normalized line, compares its count over the whole document set before and after. Lines that were only moved do not appear because their count does not change.
/// When the same line is in many places (such as table separators), the output lines are those in the documents where the count of that line increased (decreased).
/// A renamed document is counted as the same document before and after.
/// </remarks>
public static partial class MovedLines
{
    /// <param name="before">The earlier version (path → contents).</param>
    /// <param name="after">The later version (path → contents).</param>
    public static MovedLinesReport Compare(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        var renamed = PairRenames(before, after);
        var beforeLines = Lines(before, path => renamed.GetValueOrDefault(path) ?? path);
        var afterLines = Lines(after, path => path);
        var beforeCounts = CountByKey(beforeLines);
        var afterCounts = CountByKey(afterLines);

        var removed = Surplus(beforeLines, beforeCounts, afterLines, afterCounts);
        var added = Surplus(afterLines, afterCounts, beforeLines, beforeCounts);
        var kept = beforeCounts.Sum(pair => Math.Min(pair.Value, afterCounts.GetValueOrDefault(pair.Key)));
        return new MovedLinesReport(removed, added, kept);
    }

    /// <summary>The form used for matching. Blank lines are null (not counted).</summary>
    /// <remarks>
    /// Things that may change when copying (leading and trailing whitespace, link targets, heading level) are normalized.
    /// The text of links and the text of headings are kept (they are output if they change).
    /// </remarks>
    public static string? Normalize(string line)
    {
        var text = Whitespace().Replace(line, " ").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        text = HeadingMarker().Replace(text, "# ");
        return LinkTarget().Replace(text, "]()");
    }

    /// <summary>
    /// Pairs renamed documents (path in the earlier version → path in the later version). Among documents that exist on only one side, those with the same file name and
    /// an overlap of normalized lines of at least half are paired in descending order of overlap.
    /// </summary>
    /// <remarks>Rename detection by git would mean calling a git that outputs diffs (the git of the entry point for development does not output diffs; "Security notes" in the README), so we have our own.</remarks>
    public static Dictionary<string, string> PairRenames(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        var gone = before.Keys.Where(path => !after.ContainsKey(path)).ToList();
        var fresh = after.Keys.Where(path => !before.ContainsKey(path)).ToList();
        var candidates =
            from oldPath in gone
            from newPath in fresh
            where FileName(oldPath) == FileName(newPath)
            let overlap = Overlap(before[oldPath], after[newPath])
            where overlap >= 0.5
            orderby overlap descending, oldPath, newPath
            select (OldPath: oldPath, NewPath: newPath);

        var pairs = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (oldPath, newPath) in candidates)
        {
            if (!pairs.ContainsKey(oldPath) && taken.Add(newPath))
            {
                pairs[oldPath] = newPath;
            }
        }

        return pairs;
    }

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>Overlap of the sets of normalized lines (common / the larger one).</summary>
    private static double Overlap(string left, string right)
    {
        var a = KeySet(left);
        var b = KeySet(right);
        var larger = Math.Max(a.Count, b.Count);
        return larger == 0 ? 1 : (double)a.Intersect(b).Count() / larger;
    }

    private static HashSet<string> KeySet(string content) =>
        content.TrimStart('﻿').Split('\n').Select(row => Normalize(row.TrimEnd('\r'))).OfType<string>().ToHashSet(StringComparer.Ordinal);

    /// <summary>Unit of line matching. <paramref name="File"/> is the name of the document paired before and after (with renames folded).</summary>
    private readonly record struct KeyedLine(string Key, string File, DocumentLine Line);

    private static List<KeyedLine> Lines(IReadOnlyDictionary<string, string> documents, Func<string, string> fileOf)
    {
        var lines = new List<KeyedLine>();
        foreach (var (path, content) in documents.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var file = fileOf(path);
            var rows = content.TrimStart('﻿').Split('\n');
            for (var index = 0; index < rows.Length; index++)
            {
                var text = rows[index].TrimEnd('\r');
                if (Normalize(text) is { } key)
                {
                    lines.Add(new KeyedLine(key, file, new DocumentLine(path, index + 1, text)));
                }
            }
        }

        return lines;
    }

    private static Dictionary<string, int> CountByKey(List<KeyedLine> lines) =>
        lines.GroupBy(line => line.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

    /// <summary>Selects the lines whose count on this side is larger than on the other side, only as many as the surplus.</summary>
    /// <remarks>Selects lines (from the end) of the documents in which the count on this side is larger than on the other side. The same line in a document whose count does not change is not selected.</remarks>
    private static List<DocumentLine> Surplus(
        List<KeyedLine> lines,
        Dictionary<string, int> counts,
        List<KeyedLine> otherLines,
        Dictionary<string, int> otherCounts)
    {
        var otherByFile = otherLines
            .GroupBy(line => (line.Key, line.File))
            .ToDictionary(group => group.Key, group => group.Count());
        var result = new List<DocumentLine>();
        foreach (var group in lines.GroupBy(line => line.Key, StringComparer.Ordinal))
        {
            var remaining = counts[group.Key] - otherCounts.GetValueOrDefault(group.Key);
            if (remaining <= 0)
            {
                continue;
            }

            // The surplus is counted with the lines of the documents in which the count increased (decreased). Before and after a rename are compared as the same document
            foreach (var file in group.GroupBy(line => line.File, StringComparer.Ordinal))
            {
                var inFile = file.Select(line => line.Line).ToList();
                var excess = Math.Min(inFile.Count - otherByFile.GetValueOrDefault((group.Key, file.Key)), remaining);
                if (excess <= 0)
                {
                    continue;
                }

                result.AddRange(inFile.TakeLast(excess));
                remaining -= excess;
                if (remaining == 0)
                {
                    break;
                }
            }
        }

        return [.. result.OrderBy(line => line.Path, StringComparer.Ordinal).ThenBy(line => line.Line)];
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^#+ ")]
    private static partial Regex HeadingMarker();

    [GeneratedRegex(@"\]\([^)]*\)")]
    private static partial Regex LinkTarget();
}
