using System.Text;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The short name for showing an expression on a row (coding-standards-ui.md「狭い画面の決まり」). Drops casts, and if long, keeps the root variable and the tail and replaces the middle with `…`.
/// Values, Trace Log, and the right of a Code line show the same name; the full text is read on hover.
/// </summary>
internal static class ExpressionShortName
{
    /// <summary>Beyond this number of characters, the middle is dropped. Half the budget of the values to the right of a Code line.</summary>
    public const int MaxLength = 32;

    private const string Ellipsis = "…";

    /// <summary>The short name. A single name or a short expression without casts is returned as is.</summary>
    public static string Of(string expression)
    {
        var stripped = expression.Contains('(') ? DropCasts(expression) : expression;
        return stripped.Length <= MaxLength ? stripped : ElideMiddle(stripped);
    }

    /// <summary>Drops casts (`((Type)x)`, `(Type)x`) and the parentheses that become unnecessary. Keeps the parentheses of new's arguments.</summary>
    internal static string DropCasts(string expression)
    {
        var builder = new StringBuilder(expression.Length);
        Strip(expression, builder);
        return builder.ToString();
    }

    private static void Strip(string text, StringBuilder output)
    {
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var end = LiteralEnd(text, i);
                output.Append(text, i, end - i);
                i = end;
                continue;
            }

            if (c != '(')
            {
                output.Append(c);
                i++;
                continue;
            }

            var close = MatchingClose(text, i);
            if (close < 0)
            {
                // Leave an unclosed expression untouched (show an unfinished or invalid expression as is).
                output.Append(text, i, text.Length - i);
                return;
            }

            var inner = text[(i + 1)..close];
            if (IsArgumentList(output))
            {
                output.Append('(');
                Strip(inner, output);
                output.Append(')');
            }
            else if (IsCast(inner, text, close + 1))
            {
                // Drop the type, and keep reading the operand that follows as is.
            }
            else
            {
                // Grouping parentheses. The expression grammar is only a sequence of members and indexers, so emitting the content does not change the meaning.
                Strip(inner, output);
            }

            i = close + 1;
        }
    }

    // If what precedes is a name (the T of `new T`) or the close of type arguments, it is the argument list of a ctor.
    private static bool IsArgumentList(StringBuilder output)
    {
        var last = output.Length - 1;
        while (last >= 0 && output[last] == ' ')
        {
            last--;
        }

        return last >= 0 && (char.IsLetterOrDigit(output[last]) || output[last] is '_' or '>' or ']');
    }

    // A cast if the content has the form of a type name and an operand follows immediately (told apart from the grouping parentheses of `(x).Y` by whether `.` or `[` follows).
    private static bool IsCast(string inner, string text, int next)
    {
        if (next >= text.Length || !(char.IsLetterOrDigit(text[next]) || text[next] is '_' or '@' or '(' or '"' or '\''))
        {
            return false;
        }

        var type = inner.Trim();
        if (type.Length >= 2 && type[0] == '"' && type[^1] == '"')
        {
            return true;
        }

        if (type.Length == 0 || !(char.IsLetter(type[0]) || type[0] == '_'))
        {
            return false;
        }

        foreach (var ch in type)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '_' or '.' or '<' or '>' or ',' or '[' or ']' or ' ' or '?'))
            {
                return false;
            }
        }

        return true;
    }

    private static int LiteralEnd(string text, int start)
    {
        var quote = text[start];
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == quote)
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static int MatchingClose(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    i = LiteralEnd(text, i) - 1;
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when --depth == 0:
                    return i;
            }
        }

        return -1;
    }

    // Keeps the root variable and as much of the tail as fits (an indexer is one unit with the member before it). Even if the last unit does not fit, that one is kept.
    private static string ElideMiddle(string expression)
    {
        var groups = Segments(expression);
        if (groups.Count < 3)
        {
            return expression;
        }

        var root = groups[0];
        var tail = groups[^1];
        for (var g = groups.Count - 2; g >= 1; g--)
        {
            if (root.Length + Ellipsis.Length + groups[g].Length + tail.Length > MaxLength)
            {
                break;
            }

            tail = groups[g] + tail;
        }

        return root + Ellipsis + tail;
    }

    // Splits into the root (the head name and the indexers that follow. For a `new` expression, up to the close of the ctor arguments) and each `.name` with the indexers that follow it. An unreadable form is returned as one.
    private static List<string> Segments(string expression)
    {
        var position = expression.StartsWith("new ", StringComparison.Ordinal) ? NewExpressionEnd(expression) : NameEnd(expression, 0);
        if (position <= 0)
        {
            return [expression];
        }

        position = IndexersEnd(expression, position);
        var groups = new List<string> { expression[..position] };
        while (position < expression.Length)
        {
            if (expression[position] != '.')
            {
                return [expression];
            }

            var end = IndexersEnd(expression, NameEnd(expression, position + 1));
            if (end <= position + 1)
            {
                return [expression];
            }

            groups.Add(expression[position..end]);
            position = end;
        }

        return groups;
    }

    private static int NameEnd(string text, int start)
    {
        var i = start;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '@'))
        {
            i++;
        }

        return i;
    }

    // The position after skipping the `[...]` that follow. The end if not closed.
    private static int IndexersEnd(string text, int start)
    {
        var i = start;
        while (i < text.Length && text[i] == '[')
        {
            var depth = 0;
            for (; i < text.Length; i++)
            {
                if (text[i] is '"' or '\'')
                {
                    i = LiteralEnd(text, i) - 1;
                }
                else if (text[i] == '[')
                {
                    depth++;
                }
                else if (text[i] == ']' && --depth == 0)
                {
                    i++;
                    break;
                }
            }
        }

        return i;
    }

    private static int NewExpressionEnd(string text)
    {
        var open = text.IndexOf('(');
        return open < 0 ? -1 : MatchingClose(text, open) + 1;
    }
}
