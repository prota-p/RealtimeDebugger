using System.Text.RegularExpressions;

namespace RealtimeDebugger.DevCli.Css;

/// <summary>One block of scoped CSS (the selector and the list of normalized declarations).</summary>
public sealed record CssBlock(string File, string Selector, IReadOnlyList<string> Declarations);

/// <summary>Group formed by shared declarations. <see cref="Shared"/> is the declarations common to all members.</summary>
public sealed class CssGroup(HashSet<string> shared, List<CssBlock> members)
{
    public HashSet<string> Shared { get; } = shared;

    public List<CssBlock> Members { get; } = members;

    public int FileCount => Members.Select(member => member.File).Distinct(StringComparer.Ordinal).Count();
}

/// <summary>
/// Splits scoped CSS into declaration blocks and groups the blocks that share many declarations.
/// The CSS parsing is a small one of our own that adds no dependency (<c>@</c> rules are discarded along with their contents).
/// Shared by <c>dotnet dev.cs csscheck</c> (the tool for investigating) and the governance test that checks against the list of allowed groups.
/// </summary>
public static partial class CssDuplicates
{
    /// <summary>Default minimum number of shared declarations for forming a group. The governance test also uses this value.</summary>
    public const int DefaultMinShared = 5;

    /// <summary>
    /// Splits the files (path relative to <c>Components</c> and contents; the caller decides the order) into groups, and returns the groups that span 2 or more files,
    /// ordered by most shared declarations → most files → the sequence of shared declarations.
    /// </summary>
    public static IReadOnlyList<CssGroup> Report(IEnumerable<(string File, string Text)> sources, int minShared)
    {
        var blocks = sources.SelectMany(source => Parse(source.Text)
            .Where(block => block.Declarations.Count >= minShared)
            .Select(block => new CssBlock(source.File, block.Selector, block.Declarations)));
        return [.. Group(blocks, minShared)
            .Where(group => group.FileCount >= 2)
            .OrderByDescending(group => group.Shared.Count)
            .ThenByDescending(group => group.FileCount)
            .ThenBy(group => group.Shared.Order(StringComparer.Ordinal).ToList(), SequenceComparer.Instance)];
    }

    /// <summary>Compares sequences of declarations one by one from the start (the shorter one comes first).</summary>
    private sealed class SequenceComparer : IComparer<List<string>>
    {
        public static readonly SequenceComparer Instance = new();

        public int Compare(List<string>? x, List<string>? y)
        {
            for (var index = 0; index < Math.Min(x!.Count, y!.Count); index++)
            {
                var order = string.CompareOrdinal(x[index], y[index]);
                if (order != 0)
                    return order;
            }

            return x.Count.CompareTo(y.Count);
        }
    }

    /// <summary>Splits <c>selector { declaration; … }</c> into (selector, list of normalized declarations).</summary>
    public static IReadOnlyList<(string Selector, IReadOnlyList<string> Declarations)> Parse(string text)
    {
        text = Comment().Replace(text, string.Empty);
        var blocks = new List<(string, IReadOnlyList<string>)>();
        var prelude = new System.Text.StringBuilder();
        var index = 0;
        while (index < text.Length)
        {
            var ch = text[index];
            if (ch == '{')
            {
                var body = ReadBlock(text, index + 1, out index);
                var selector = Collapse(prelude.ToString());
                prelude.Clear();
                if (selector.StartsWith('@'))
                    continue;
                var declarations = body.Split(';').Select(NormalizeDeclaration).OfType<string>().ToList();
                if (declarations.Count > 0)
                    blocks.Add((selector, declarations));
                continue;
            }

            if (ch == '}')
                prelude.Clear();
            else
                prelude.Append(ch);
            index++;
        }

        return blocks;
    }

    /// <summary>
    /// Forms groups of shared declarations.
    /// </summary>
    /// <remarks>
    /// An exact match would miss the same look that differs only in how the color or font is written, so the decision uses the number in common with the "declarations common to all members" of the group.
    /// Grouping is agglomerative: "merge first the 2 groups that currently have the most in common". If blocks were added one by one in order, an unrelated block that happened to overlap by just the minimum number
    /// would enter first and shrink the shared set, and the real counterpart could no longer enter (the run chip and the Trace Log chip were split because the status bar cut in).
    /// The condition for merging is "at least the minimum number in common", so the shared declarations of a group are always at least the minimum number.
    /// </remarks>
    public static List<CssGroup> Group(IEnumerable<CssBlock> blocks, int minShared)
    {
        var groups = blocks
            .OrderByDescending(block => block.Declarations.Count)
            .ThenBy(block => block.File, StringComparer.Ordinal)
            .ThenBy(block => block.Selector, StringComparer.Ordinal)
            .Select(block => new CssGroup(new HashSet<string>(block.Declarations, StringComparer.Ordinal), [block]))
            .ToList();
        while (true)
        {
            (int, int)? best = null;
            var bestCount = minShared - 1;
            for (var i = 0; i < groups.Count; i++)
            {
                for (var j = i + 1; j < groups.Count; j++)
                {
                    var count = groups[i].Shared.Count(groups[j].Shared.Contains);
                    if (count > bestCount)
                        (best, bestCount) = ((i, j), count);
                }
            }

            if (best is not var (left, right))
                return groups;
            groups[left].Shared.IntersectWith(groups[right].Shared);
            groups[left].Members.AddRange(groups[right].Members);
            groups.RemoveAt(right);
        }
    }

    /// <summary>The contents of quotes are display strings such as <c>content: "…"</c>, so their case is kept.</summary>
    private static string LowerOutsideQuotes(string text) =>
        string.Concat(Quoted().Split(text).Select(part => part.StartsWith('"') || part.StartsWith('\'') ? part : part.ToLowerInvariant()));

    private static string Collapse(string text) =>
        CommaSpacing().Replace(Whitespace().Replace(text, " "), ", ").Trim();

    private static string? NormalizeDeclaration(string text)
    {
        var colon = text.IndexOf(':');
        return colon < 0
            ? null
            : $"{Collapse(LowerOutsideQuotes(text[..colon]))}: {Collapse(LowerOutsideQuotes(text[(colon + 1)..]))}";
    }

    /// <summary>Returns up to the matching <c>}</c>. Nested blocks (rules inside an <c>@</c> rule) are skipped along with their bodies.</summary>
    private static string ReadBlock(string text, int start, out int next)
    {
        var depth = 1;
        for (var index = start; index < text.Length; index++)
        {
            if (text[index] == '{')
            {
                depth++;
            }
            else if (text[index] == '}' && --depth == 0)
            {
                next = index + 1;
                return text[start..index];
            }
        }

        next = text.Length;
        return text[start..];
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("(\"[^\"]*\"|'[^']*')")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\s*,\s*")]
    private static partial Regex CommaSpacing();
}
