using System.Text.RegularExpressions;

namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>Markdown heading. <paramref name="Title"/> has the backquotes removed.</summary>
public sealed record MarkdownHeading(int Level, string Title, int Line);

/// <summary>How to read Markdown, shared by the document rules (masking code, headings, matching references to headings).</summary>
public static partial class MarkdownText
{
    /// <summary>Masks code blocks and code spans with spaces (so that links and names in examples are not picked up). Lines are kept, so positions can be counted as they are.</summary>
    public static string MaskCode(string text) => Mask(CodeSpan(), Mask(CodeBlock(), text));

    /// <summary>
    /// Form for reading references to headings. Masks code blocks and code spans that contain the whole form of a reference (examples of how to write one, such as <c>`x.md「見出し」`</c>),
    /// and only removes the backquotes of other code spans (keeps <c>`.rtd/SKILL.md`「Access Token」</c> and <c>`.rtd/`</c> in a heading).
    /// </summary>
    public static string MaskCodeBlocksAndUnquote(string text) =>
        CodeSpan().Replace(Mask(CodeBlock(), text), span => span.Value.Contains('「') ? string.Empty : span.Value[1..^1]);

    /// <summary>Content of the code blocks and code spans, and their start lines (picks up names and paths of code, not examples).</summary>
    public static IReadOnlyList<(string Text, int Line)> CodeFragments(string text)
    {
        var fragments = new List<(string, int)>();
        foreach (Match block in CodeBlock().Matches(text))
            fragments.Add((block.Value[3..^3], LineAt(text, block.Index)));
        foreach (Match span in CodeSpan().Matches(Mask(CodeBlock(), text)))
            fragments.Add((span.Value[1..^1], LineAt(text, span.Index)));
        return fragments;
    }

    /// <summary>
    /// Masks code and link targets. If <paramref name="linkText"/> is true, also masks the link text
    /// (<c>[taskNN](…)</c> is the prescribed form of a single link to the background, so it is not looked at when searching for history).
    /// </summary>
    public static string MaskCodeAndLinks(string text, bool linkText) =>
        Mask(linkText ? WholeLink() : LinkTarget(), MaskCode(text));

    public static IReadOnlyList<MarkdownHeading> Headings(string text)
    {
        var lines = Mask(CodeBlock(), text).Split('\n');
        var headings = new List<MarkdownHeading>();
        for (var index = 0; index < lines.Length; index++)
        {
            var match = Heading().Match(lines[index].TrimEnd('\r'));
            if (match.Success)
                headings.Add(new MarkdownHeading(match.Groups[1].Length, match.Groups[2].Value.Trim().Replace("`", string.Empty), index + 1));
        }

        return headings;
    }

    /// <summary>
    /// Whether "heading" or "section &gt; subsection" exists. Headings match by prefix (a heading with a subtitle can be written by its first part alone).
    /// For "section &gt; subsection", finds the parent, and then looks for the child under it (until the next heading of the same or a shallower level).
    /// </summary>
    public static bool HeadingExists(IReadOnlyList<MarkdownHeading> headings, string title)
    {
        var start = 0;
        var parentLevel = 0;
        var parts = title.Split('>').Select(part => part.Trim()).ToList();
        for (var depth = 0; depth < parts.Count; depth++)
        {
            var found = -1;
            for (var index = start; index < headings.Count; index++)
            {
                if (depth > 0 && headings[index].Level <= parentLevel)
                    break;
                if (headings[index].Title.StartsWith(parts[depth], StringComparison.Ordinal) ||
                    parts[depth].StartsWith(headings[index].Title, StringComparison.Ordinal))
                {
                    found = index;
                    break;
                }
            }

            if (found < 0)
                return false;
            parentLevel = headings[found].Level;
            start = found + 1;
        }

        return true;
    }

    /// <summary>The anchor a renderer gives a heading: lower case, spaces to hyphens, and only letters, digits, hyphens and underscores kept.</summary>
    public static string AnchorOf(string title) =>
        string.Concat(title.Trim().ToLowerInvariant()
            .Where(character => char.IsLetterOrDigit(character) || character is ' ' or '-' or '_')
            .Select(character => character == ' ' ? '-' : character));

    public static int LineAt(string text, int index)
    {
        var line = 1;
        for (var position = 0; position < index; position++)
        {
            if (text[position] == '\n')
                line++;
        }

        return line;
    }

    private static string Mask(Regex pattern, string text) =>
        pattern.Replace(text, match => new string([.. match.Value.Select(character => character == '\n' ? '\n' : ' ')]));

    [GeneratedRegex("```.*?```", RegexOptions.Singleline)]
    private static partial Regex CodeBlock();

    [GeneratedRegex("`[^`\n]*`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\]\([^)\s]*\)")]
    private static partial Regex LinkTarget();

    [GeneratedRegex(@"\[[^\]\n]*\]\([^)\s]*\)")]
    private static partial Regex WholeLink();

    [GeneratedRegex(@"^(#+)\s+(.*)$")]
    private static partial Regex Heading();
}
