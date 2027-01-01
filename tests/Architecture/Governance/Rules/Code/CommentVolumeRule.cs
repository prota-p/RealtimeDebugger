using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Architecture.Governance.Comments;
using RealtimeDebugger.Tests.Architecture.Governance.Core;
using RealtimeDebugger.Tests.Architecture.Governance.Docs;
using RealtimeDebugger.Tests.Architecture.Governance.Rules.Docs;

namespace RealtimeDebugger.Tests.Architecture.Governance.Rules.Code;

/// <summary>Current value of the comment ratio (only ever decreases). <paramref name="Group"/> is the name of a module or "tests".</summary>
public sealed record CommentRatioAllowance(string Group, double AllowedPercent, string Reason);

/// <summary>
/// Set of rules that check the volume of comments in code (the length of a single one in <c>.cs</c> is RTD1702 of the Analyzer).
/// </summary>
/// <remarks>
/// The number of characters counts characters other than whitespace. Comment characters are counted without delimiters (such as <c>//</c>, <c>///</c>, <c>/* */</c>) and tags; code characters are the whole file minus the comment characters.
/// For <c>.cs</c>, extracts <c>//</c> and <c>///</c> at the start of a line; for <c>.razor</c>, <c>.css</c> and <c>.js</c>, extracts with <see cref="SourceComments"/>.
/// </remarks>
public static partial class CommentVolumeRule
{
    /// <summary>Margin for requiring the value to be lowered when the ratio has gone down (1 point or more below the current value). Avoids requiring a fix of the value every time code grows.</summary>
    public const double RatioSlack = 1.0;

    /// <summary>Turns what was found into the result of a rule (assembled from the test side).</summary>
    public static RuleResult Result(RuleIdentity identity, IReadOnlyList<RuleFinding> findings) => RuleResults.From(identity, findings);

    /// <summary>Comments of one file (extracted as text).</summary>
    public sealed record FileComments(string Path, IReadOnlyList<(string Text, int Line, int Lines)> Comments, int CommentChars, int CodeChars);

    public static FileComments Read(string path, string text)
    {
        var comments = new List<(string, int, int)>();
        var shapeDocChars = 0;
        if (path.EndsWith(".cs", StringComparison.Ordinal))
        {
            var rows = text.Replace("\r\n", "\n").Split('\n');
            var shapeDocs = ExternalShapeDocLines(rows);
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index].TrimStart();
                if (row.StartsWith("///", StringComparison.Ordinal))
                {
                    var comment = Tag().Replace(row[3..], string.Empty);
                    comments.Add((comment, index + 1, 1));
                    if (shapeDocs.Contains(index))
                        shapeDocChars += NonSpace(comment);
                }
                else if (row.StartsWith("//", StringComparison.Ordinal))
                {
                    comments.Add((row[2..], index + 1, 1));
                }
            }
        }
        else
        {
            foreach (var comment in SourceComments.Extract(path, text))
            {
                var line = text.AsSpan(0, comment.Index).Count('\n') + 1;
                comments.Add((Delimiter().Replace(comment.Text, string.Empty), line, comment.Text.Count(character => character == '\n') + 1));
            }
        }

        // The docs of the fields of an External Shape are not counted in the ratio (they are neither comments nor code. Their volume grows with the number of fields, and RTD1904 restricts their characters)
        var commentChars = comments.Sum(comment => NonSpace(comment.Item1));
        return new FileComments(path, comments, commentChars - shapeDocChars, Math.Max(0, NonSpace(text) - commentChars));
    }

    /// <summary>Indexes of the doc lines of types with <c>[Governance.ExternalShape]</c> (<c>///</c> before the type, and <c>///</c> inside the body).</summary>
    /// <remarks>The extent of the body is followed by the number of braces (read as text. The body of an External Shape has only fields and values, so the premise is that braces inside strings are not counted).</remarks>
    private static HashSet<int> ExternalShapeDocLines(string[] rows)
    {
        var lines = new HashSet<int>();
        for (var index = 0; index < rows.Length; index++)
        {
            if (rows[index].Trim() != "[Governance.ExternalShape]")
                continue;

            for (var above = index - 1; above >= 0 && IsAboveShapeMark(rows[above].TrimStart()); above--)
                lines.Add(above);

            var depth = 0;
            var opened = false;
            for (var below = index + 1; below < rows.Length; below++)
            {
                if (rows[below].TrimStart().StartsWith("///", StringComparison.Ordinal))
                    lines.Add(below);
                else if (!rows[below].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    depth += rows[below].Count(character => character == '{') - rows[below].Count(character => character == '}');
                    opened |= rows[below].Contains('{');
                }

                if ((opened && depth <= 0) || (!opened && rows[below].TrimEnd().EndsWith(';')))
                    break;
            }
        }

        return lines;
    }

    /// <summary>Line above the mark that is contiguous with the doc of the type (doc, <c>#pragma</c>, other attributes. The role tag attribute comes between the doc and the mark).</summary>
    private static bool IsAboveShapeMark(string row) =>
        row.StartsWith("///", StringComparison.Ordinal) || row.StartsWith("#pragma", StringComparison.Ordinal) || row.StartsWith('[');

    /// <summary>Number of lines of one comment in <c>.razor</c>, <c>.css</c> and <c>.js</c> (consecutive lines of <c>//</c> are grouped into one).</summary>
    public static IReadOnlyList<RuleFinding> FindLongBlocks(IEnumerable<FileComments> files, int maxLines)
    {
        var findings = new List<RuleFinding>();
        foreach (var file in files.Where(file => !file.Path.EndsWith(".cs", StringComparison.Ordinal)))
        {
            var runStart = 0;
            var runEnd = -1;
            var runLines = 0;
            void Flush()
            {
                if (runLines > maxLines)
                    findings.Add(new RuleFinding($"{file.Path}:{runStart}", $"A block of comments has {runLines} lines (limit {maxLines})"));
            }

            // /// inside @code is XML doc, and the Analyzer (RTD1702) checks it by the characters of <summary> / <remarks>
            foreach (var (_, line, lines) in file.Comments.Where(comment => !comment.Text.StartsWith('/')).OrderBy(comment => comment.Line))
            {
                if (lines == 1 && line == runEnd + 1)
                {
                    runEnd = line;
                    runLines++;
                    continue;
                }

                Flush();
                runStart = line;
                runEnd = line + lines - 1;
                runLines = lines;
            }

            Flush();
        }

        return findings;
    }

    /// <summary>Comment ratio of each group (%).</summary>
    public static IReadOnlyDictionary<string, double> Ratios(IEnumerable<FileComments> files, Func<string, string?> groupOf) =>
        files.Select(file => (Group: groupOf(file.Path), file))
            .Where(entry => entry.Group is not null)
            .GroupBy(entry => entry.Group!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => 100.0 * group.Sum(entry => entry.file.CommentChars) / Math.Max(1, group.Sum(entry => entry.file.CodeChars)),
                StringComparer.Ordinal);

    /// <summary>Groups whose ratio rose above the current value, whose value can be lowered, or that have no value.</summary>
    public static IReadOnlyList<RuleFinding> FindRatioChanges(IReadOnlyDictionary<string, double> ratios, IReadOnlyList<CommentRatioAllowance> allowances,
        double ceilingPercent)
    {
        var findings = new List<RuleFinding>();
        foreach (var (group, ratio) in ratios.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var allowance = allowances.FirstOrDefault(entry => entry.Group == group);
            var allowed = allowance?.AllowedPercent ?? ceilingPercent;
            if (ratio > allowed)
                findings.Add(new RuleFinding(group, $"The comment ratio increased to {ratio:F1}% (current value {allowed:F1}%)"));
            else if (allowance is not null && ratio < allowance.AllowedPercent - RatioSlack)
                findings.Add(new RuleFinding(group, $"The comment ratio decreased to {ratio:F1}%. Lower the current value from {allowance.AllowedPercent:F1} to {Math.Ceiling(ratio * 10) / 10:F1}"));
        }

        findings.AddRange(allowances.Where(entry => !ratios.ContainsKey(entry.Group))
            .Select(entry => new RuleFinding(entry.Group, "The group of the current value does not exist. Delete it from the table")));
        return findings;
    }

    /// <summary>Sentences of comments that are written as the same sentence in a document of the current rules.</summary>
    public static IReadOnlyList<RuleFinding> FindDocumentDuplicates(IEnumerable<FileComments> files, DocumentTree tree, IReadOnlyList<DocumentEntry> documents)
    {
        var documented = documents
            .Where(document => document.Kind == DocumentKind.Current)
            .SelectMany(document => MarkdownText.MaskCode(tree.Read(document.Path)).Split(['。', '\n']))
            .Select(DuplicateSentenceRule.Normalize)
            .Where(key => key.Length >= DuplicateSentenceRule.MinimumLength)
            .ToHashSet(StringComparer.Ordinal);
        return
        [
            .. files.SelectMany(file => CommentSentences(file).Select(sentence => (file.Path, sentence.Line, sentence.Key)))
                .Where(sentence => documented.Contains(sentence.Key))
                .Select(sentence => new RuleFinding($"{sentence.Path}:{sentence.Line}",
                    $"The same sentence is in a document (\"{DuplicateSentenceRule.Term(sentence.Key)}…\"). Make the comment the main point and document name「heading」")),
        ];
    }

    /// <summary>Type names written in the prose of XML doc (outside <c>&lt;see cref&gt;</c> and <c>&lt;c&gt;</c>). A name that is the same as a canonical in the glossary is allowed as a term.</summary>
    public static IReadOnlyList<RuleFinding> FindPlainTypeNames(IEnumerable<(string Path, string Text)> sources, IReadOnlySet<string> typeNames,
        IReadOnlySet<string> terms)
    {
        var findings = new List<RuleFinding>();
        foreach (var (path, text) in sources)
        {
            var rows = text.Replace("\r\n", "\n").Split('\n');
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index].TrimStart();
                if (!row.StartsWith("///", StringComparison.Ordinal))
                    continue;
                var prose = Tag().Replace(CodeOrCref().Replace(row[3..], string.Empty), string.Empty);
                foreach (Match word in Word().Matches(prose))
                {
                    // A one-word name (Entry, Point) cannot be told from an ordinary English word at the start of a sentence.
                    if (IsCompoundName(word.Value) && typeNames.Contains(word.Value) && !terms.Contains(word.Value))
                        findings.Add(new RuleFinding($"{path}:{index + 1}", $"Write the type name {word.Value} as <see cref=\"{word.Value}\"/> (it follows a rename)"));
                }
            }
        }

        return findings;
    }

    private static IEnumerable<(int Line, string Key)> CommentSentences(FileComments file) =>
        file.Comments.SelectMany(comment => comment.Text.Split('。').Select(sentence => (comment.Line, Key: DuplicateSentenceRule.Normalize(sentence))))
            .Where(sentence => sentence.Key.Length >= DuplicateSentenceRule.MinimumLength);

    private static bool IsCompoundName(string name) => name.Count(char.IsUpper) >= 2;

    private static int NonSpace(string text) => text.Count(character => !char.IsWhiteSpace(character));

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    /// <summary>
    /// Japanese written in a piece of text (a whole line of a file, or one comment). A heading of a document quoted in 「」 is not counted:
    /// the documents are Japanese, and a reference must spell the heading as the document does.
    /// </summary>
    public static IReadOnlyList<RuleFinding> FindJapanese(string path, IEnumerable<(string Text, int Line)> pieces)
    {
        var findings = new List<RuleFinding>();
        foreach (var (text, line) in pieces)
        {
            var match = Japanese().Match(QuotedHeading().Replace(text, string.Empty));
            if (match.Success)
                findings.Add(new RuleFinding($"{path}:{line}", $"Japanese text: {match.Value}"));
        }

        return findings;
    }

    [GeneratedRegex(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]+")]
    private static partial Regex Japanese();

    [GeneratedRegex("「[^」\n]*」")]
    private static partial Regex QuotedHeading();

    [GeneratedRegex(@"<see\s+cref=""[^""]*""\s*/>|<c>.*?</c>|`[^`]*`")]
    private static partial Regex CodeOrCref();

    [GeneratedRegex(@"^\s*(/\*|\*/|@\*|\*@|<!--|-->|//)|(\*/|\*@|-->)\s*$", RegexOptions.Multiline)]
    private static partial Regex Delimiter();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.])[A-Z][A-Za-z0-9]+(?![A-Za-z0-9_])")]
    private static partial Regex Word();
}
