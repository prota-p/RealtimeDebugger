namespace RealtimeDebugger.UI.Projections;

/// <summary>The range of a non-default token within a line (0-based columns).</summary>
public readonly record struct SyntaxSpan(int Start, int Length, CodeTokenKind Kind);

/// <summary>
/// The tokenization of one source file (ui/overview.md「表示するソースコードの意味論」). To paint the continuation of comments and strings that span lines correctly,
/// the file is tokenized once from the head and held per line. Meaning (such as type names) is not looked at.
/// </summary>
/// <remarks>
/// For Razor, only the inside of C# blocks (<c>@code</c> / <c>@functions</c> / <c>@{ }</c>) is tokenized as C#; outside, only comments (<c>@* *@</c>, <c>&lt;!-- --&gt;</c>) are.
/// This is so that English words in plain text are not mistaken for keywords.
/// An immutable value that only holds the result of the tokenization (the rules are in <see cref="SyntaxLexer"/>).
/// </remarks>
public sealed record SourceSyntax
{
    private static readonly IReadOnlyList<SyntaxSpan> NoSpans = [];

    private readonly IReadOnlyList<SyntaxSpan>[] _lines;

    private SourceSyntax(string path, IReadOnlyList<string> sourceLines, IReadOnlyList<SyntaxSpan>[] lines)
    {
        Path = path;
        SourceLines = sourceLines;
        _lines = lines;
    }

    /// <summary>No coloring (everything is the default).</summary>
    public static SourceSyntax Plain { get; } = new(string.Empty, [], []);

    private string Path { get; }

    private IReadOnlyList<string> SourceLines { get; }

    /// <summary>
    /// Tokenizes a file. If <paramref name="previous"/> has the same path and the same content, returns it without tokenizing again
    /// (the pane reads the file again on every redraw, so the content is compared).
    /// </summary>
    public static SourceSyntax For(string path, IReadOnlyList<string> sourceLines, SourceSyntax? previous = null)
    {
        if (previous is not null
            && string.Equals(previous.Path, path, StringComparison.Ordinal)
            && previous.SourceLines.SequenceEqual(sourceLines, StringComparer.Ordinal))
        {
            return previous;
        }

        var isRazor = path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase);
        return new SourceSyntax(path, sourceLines, SyntaxLexer.Lex(sourceLines, isRazor));
    }

    /// <summary>The ranges of the non-default tokens of a line (1-based). In ascending column order, without overlaps.</summary>
    public IReadOnlyList<SyntaxSpan> SpansOf(int lineNumber) =>
        lineNumber >= 1 && lineNumber <= _lines.Length ? _lines[lineNumber - 1] : NoSpans;

    /// <summary>Splits a line from <paramref name="start"/> (0-based) to <paramref name="endExclusive"/> into token pieces. Concatenated, they are the text of the range.</summary>
    public IReadOnlyList<CodeToken> Tokens(int lineNumber, string text, int start, int endExclusive)
    {
        var spans = SpansOf(lineNumber);
        List<CodeToken>? tokens = null;
        var position = start;
        foreach (var span in spans)
        {
            var spanEnd = span.Start + span.Length;
            if (spanEnd <= position)
            {
                continue;
            }

            if (span.Start >= endExclusive)
            {
                break;
            }

            tokens ??= [];
            var from = Math.Max(span.Start, position);
            if (from > position)
            {
                tokens.Add(new CodeToken(text[position..from]));
            }

            var to = Math.Min(spanEnd, endExclusive);
            tokens.Add(new CodeToken(text[from..to], span.Kind));
            position = to;
        }

        if (tokens is null)
        {
            return [new CodeToken(text[start..endExclusive])];
        }

        if (position < endExclusive)
        {
            tokens.Add(new CodeToken(text[position..endExclusive]));
        }

        return tokens;
    }
}
