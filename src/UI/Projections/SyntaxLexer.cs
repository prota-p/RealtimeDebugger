namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// A small tokenizer for C# and Razor (four kinds: keyword, string, comment, other). Scans the file once from the head while holding the state that spans lines
/// (multi-line comments, verbatim strings, raw strings, the brace depth of Razor's C# blocks).
/// </summary>
/// <remarks>An interpolated string is painted as a string including the expressions inside it (nested strings inside an expression are not told apart).</remarks>
internal static class SyntaxLexer
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        // Reserved words
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long",
        "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
        "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
        "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
        "volatile", "while",

        // Commonly used contextual keywords (among the words that can also be identifiers, those rarely seen as identifiers)
        "var", "async", "await", "record", "init", "get", "set", "yield", "when", "nameof", "partial", "where", "required",
        "with", "and", "or", "not",
    };

    // Look up words without cutting them out into strings (the whole file is scanned, so avoid an allocation per word).
    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> KeywordLookup = Keywords.GetAlternateLookup<ReadOnlySpan<char>>();

    public static IReadOnlyList<SyntaxSpan>[] Lex(IReadOnlyList<string> lines, bool isRazor)
    {
        var lexer = new Lexer(isRazor);
        var result = new IReadOnlyList<SyntaxSpan>[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            result[i] = lexer.Line(lines[i]);
        }

        return result;
    }

    private enum Mode
    {
        Code,
        BlockComment,
        Verbatim,
        Raw,
        Markup,
        RazorComment,
        HtmlComment,
    }

    private sealed class Lexer(bool isRazor)
    {
        private static readonly IReadOnlyList<SyntaxSpan> NoSpans = [];

        private Mode _mode = isRazor ? Mode.Markup : Mode.Code;
        private int _rawQuotes;

        // The brace depth of Razor's C# block. 0 is outside a block (not used for C# files).
        private int _razorDepth;

        // After @code / @functions, waiting for the `{` that opens the block (it may come on the next line).
        private bool _awaitingBlock;
        private List<SyntaxSpan>? _spans;

        public IReadOnlyList<SyntaxSpan> Line(string text)
        {
            _spans = null;
            var i = 0;
            while (i < text.Length)
            {
                i = _mode switch
                {
                    Mode.Code => StepCode(text, i),
                    Mode.BlockComment => Until(text, i, "*/", CodeTokenKind.Comment, Mode.Code),
                    Mode.Verbatim => ContinueVerbatim(text, i),
                    Mode.Raw => ContinueRaw(text, i),
                    Mode.Markup => StepMarkup(text, i),
                    Mode.RazorComment => Until(text, i, "*@", CodeTokenKind.Comment, Mode.Markup),
                    Mode.HtmlComment => Until(text, i, "-->", CodeTokenKind.Comment, Mode.Markup),
                    _ => text.Length,
                };
            }

            return _spans ?? NoSpans;
        }

        private int StepCode(string text, int i)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (c == '/' && next == '/')
            {
                Add(i, text.Length - i, CodeTokenKind.Comment);
                return text.Length;
            }

            if (c == '/' && next == '*')
            {
                _mode = Mode.BlockComment;
                Add(i, 2, CodeTokenKind.Comment);
                return Until(text, i + 2, "*/", CodeTokenKind.Comment, Mode.Code);
            }

            if (c is '$' or '@' or '"' && StringAt(text, i) is { } end)
            {
                return end;
            }

            if (c == '\'')
            {
                var close = EndOfQuoted(text, i + 1, '\'');
                Add(i, close - i, CodeTokenKind.String);
                return close;
            }

            if (c == '#' && text.AsSpan(0, i).IsWhiteSpace())
            {
                // For preprocessor directives (such as #if, #region), paint only the directive word.
                var wordEnd = WordEnd(text, i + 1);
                Add(i, wordEnd - i, CodeTokenKind.Keyword);
                return wordEnd;
            }

            if (c == '@' && next != '\0' && IsWordStart(next))
            {
                // A verbatim identifier (@class) is not a keyword.
                return WordEnd(text, i + 1);
            }

            if (IsWordStart(c))
            {
                var wordEnd = WordEnd(text, i);
                if (KeywordLookup.Contains(text.AsSpan(i, wordEnd - i)))
                {
                    Add(i, wordEnd - i, CodeTokenKind.Keyword);
                }

                return wordEnd;
            }

            if (_razorDepth > 0)
            {
                if (c == '{')
                {
                    _razorDepth++;
                }
                else if (c == '}' && --_razorDepth == 0)
                {
                    _mode = Mode.Markup;
                }
            }

            return i + 1;
        }

        // A string if `"` comes after the prefix of `$` and `@`. Tells apart raw (`"""`), verbatim (`@"`), and ordinary (`"` / `$"`) strings. Null if not a string.
        private int? StringAt(string text, int i)
        {
            var j = i;
            var verbatim = false;
            while (j < text.Length && text[j] is '$' or '@')
            {
                verbatim |= text[j] == '@';
                j++;
            }

            if (j >= text.Length || text[j] != '"')
            {
                return null;
            }

            var quotes = RunLength(text, j, '"');
            if (!verbatim && quotes >= 3)
            {
                _rawQuotes = quotes;
                _mode = Mode.Raw;
                Add(i, j + quotes - i, CodeTokenKind.String);
                return ContinueRaw(text, j + quotes);
            }

            if (verbatim)
            {
                _mode = Mode.Verbatim;
                Add(i, j + 1 - i, CodeTokenKind.String);
                return ContinueVerbatim(text, j + 1);
            }

            var close = EndOfQuoted(text, j + 1, '"');
            Add(i, close - i, CodeTokenKind.String);
            return close;
        }

        private int ContinueVerbatim(string text, int i)
        {
            var j = i;
            while (j < text.Length)
            {
                if (text[j] == '"')
                {
                    if (j + 1 < text.Length && text[j + 1] == '"')
                    {
                        j += 2;
                        continue;
                    }

                    _mode = Mode.Code;
                    Add(i, j + 1 - i, CodeTokenKind.String);
                    return j + 1;
                }

                j++;
            }

            Add(i, text.Length - i, CodeTokenKind.String);
            return text.Length;
        }

        private int ContinueRaw(string text, int i)
        {
            var j = i;
            while (j < text.Length)
            {
                if (text[j] == '"')
                {
                    var run = RunLength(text, j, '"');
                    if (run >= _rawQuotes)
                    {
                        _mode = Mode.Code;
                        Add(i, j + run - i, CodeTokenKind.String);
                        return j + run;
                    }

                    j += run;
                    continue;
                }

                j++;
            }

            Add(i, text.Length - i, CodeTokenKind.String);
            return text.Length;
        }

        private int StepMarkup(string text, int i)
        {
            var c = text[i];
            if (c == '@' && i + 1 < text.Length)
            {
                var next = text[i + 1];
                if (next == '*')
                {
                    _mode = Mode.RazorComment;
                    Add(i, 2, CodeTokenKind.Comment);
                    return Until(text, i + 2, "*@", CodeTokenKind.Comment, Mode.Markup);
                }

                if (next == '@')
                {
                    return i + 2;
                }

                if (next == '{')
                {
                    EnterBlock();
                    return i + 2;
                }

                if (IsWordStart(next))
                {
                    var wordEnd = WordEnd(text, i + 1);
                    var word = text[(i + 1)..wordEnd];
                    if (word is "code" or "functions")
                    {
                        Add(i, wordEnd - i, CodeTokenKind.Keyword);
                        _awaitingBlock = true;
                    }

                    return wordEnd;
                }
            }

            if (c == '<' && string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
            {
                _mode = Mode.HtmlComment;
                Add(i, 4, CodeTokenKind.Comment);
                return Until(text, i + 4, "-->", CodeTokenKind.Comment, Mode.Markup);
            }

            if (_awaitingBlock && !char.IsWhiteSpace(c))
            {
                _awaitingBlock = false;
                if (c == '{')
                {
                    EnterBlock();
                }
            }

            return i + 1;
        }

        private void EnterBlock()
        {
            _mode = Mode.Code;
            _razorDepth = 1;
        }

        // Paints with <paramref name="kind"/> up to the closing mark. If found, moves to the state <paramref name="after"/>; otherwise paints to the end of the line and carries the state over.
        private int Until(string text, int i, string close, CodeTokenKind kind, Mode after)
        {
            var at = text.IndexOf(close, i, StringComparison.Ordinal);
            if (at < 0)
            {
                Add(i, text.Length - i, kind);
                return text.Length;
            }

            var end = at + close.Length;
            Add(i, end - i, kind);
            _mode = after;
            return end;
        }

        private void Add(int start, int length, CodeTokenKind kind)
        {
            if (length <= 0)
            {
                return;
            }

            _spans ??= [];
            if (_spans.Count > 0 && _spans[^1] is var last && last.Kind == kind && last.Start + last.Length == start)
            {
                _spans[^1] = last with { Length = last.Length + length };
                return;
            }

            _spans.Add(new SyntaxSpan(start, length, kind));
        }

        // Ordinary string and character literals do not span lines. Without a close, up to the end of the line.
        private static int EndOfQuoted(string text, int i, char quote)
        {
            var j = i;
            while (j < text.Length)
            {
                if (text[j] == '\\')
                {
                    j += 2;
                    continue;
                }

                if (text[j] == quote)
                {
                    return j + 1;
                }

                j++;
            }

            return text.Length;
        }

        private static int RunLength(string text, int i, char c)
        {
            var j = i;
            while (j < text.Length && text[j] == c)
            {
                j++;
            }

            return j - i;
        }

        private static bool IsWordStart(char c) => char.IsLetter(c) || c == '_';

        private static int WordEnd(string text, int i)
        {
            var j = i;
            while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_'))
            {
                j++;
            }

            return j;
        }
    }
}
