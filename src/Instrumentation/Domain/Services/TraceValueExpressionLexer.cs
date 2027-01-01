using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Lexical analysis of Trace Value Expressions. Accepts only a subset of the C# lexical rules (identifiers, keywords, number / string / character literals, and separator and operator symbols).</summary>
/// <remarks>A token (Token) is an intermediate representation used only with the parser, so it is nested here.</remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueExpressionLexer
{
    public enum TokenKind
    {
        Identifier,
        Keyword,
        Literal,
        Punctuation,
        End
    }

    /// <summary>One token. Position is the start position in the expression string (0-based).</summary>
    public readonly struct Token
    {
        public Token(TokenKind kind, string text, int position, object? literalValue = null, Type? literalType = null)
        {
            Kind = kind;
            Text = text;
            Position = position;
            LiteralValue = literalValue;
            LiteralType = literalType;
        }

        public TokenKind Kind { get; }

        /// <summary>String of the identifier, keyword, or symbol. For a verbatim identifier (<c>@name</c>), the name without <c>@</c>.</summary>
        public string Text { get; }

        public int Position { get; }

        public object? LiteralValue { get; }

        /// <summary>Static type of the literal. null for the <c>null</c> literal.</summary>
        public Type? LiteralType { get; }

        public bool IsPunctuation(char c) => Kind == TokenKind.Punctuation && Text.Length == 1 && Text[0] == c;

        /// <summary>Whether it is the operator (a symbol, including two-character ones).</summary>
        public bool IsOperator(string op) => Kind == TokenKind.Punctuation && Text == op;

        public bool IsKeyword(string keyword) => Kind == TokenKind.Keyword && Text == keyword;
    }

    /// <summary>Returns the tokens in order. Reads only as much as needed (an error becomes an exception when it is read). Returns one End at the end.</summary>
    public static IEnumerable<Token> Tokenize(string expression)
    {
        var i = 0;

        while (i < expression.Length)
        {
            var c = expression[i];

            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (IsIdentifierStart(c) || (c == '@' && i + 1 < expression.Length && IsIdentifierStart(expression[i + 1])))
            {
                yield return ReadIdentifier(expression, ref i);
                continue;
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < expression.Length && char.IsDigit(expression[i + 1])))
            {
                yield return ReadNumber(expression, ref i);
                continue;
            }

            if (c == '"')
            {
                yield return ReadString(expression, ref i);
                continue;
            }

            if (c == '\'')
            {
                yield return ReadChar(expression, ref i);
                continue;
            }

            var punctuation = ReadPunctuation(expression, i);
            yield return new Token(TokenKind.Punctuation, punctuation, i);
            i += punctuation.Length;
        }

        yield return new Token(TokenKind.End, string.Empty, expression.Length);
    }

    /// <summary>One symbol (a two-character operator is one token). A symbol that is not accepted is rejected with a reason suited to what was being written.</summary>
    private static string ReadPunctuation(string expression, int i)
    {
        var c = expression[i];
        var next = i + 1 < expression.Length ? expression[i + 1] : '\0';
        switch (c)
        {
            case '.':
            case '[':
            case ']':
            case '(':
            case ')':
            case ',':
            case ':':
                return c.ToString();

            case '+':
            case '-':
            case '*':
            case '/':
            case '%':
                // ++, --, and compound assignments are one token (as in C#, the longer one is read first).
                if ((c == '+' || c == '-') && next == c)
                {
                    return c.ToString() + c;
                }

                return next == '=' ? c + "=" : c.ToString();

            case '=':
                if (next == '=')
                {
                    return "==";
                }

                if (next == '>')
                {
                    return "=>";
                }

                return "=";

            case '!':
                return next == '=' ? "!=" : "!";

            case '<':
            case '>':
                if (next == c)
                {
                    // The closing of type arguments (List<List<int>>) is read one character at a time. Shifts are not accepted.
                    if (c == '<')
                    {
                        throw new TraceValueExpressionParseException("Shift operators are not supported.", i);
                    }

                    return ">";
                }

                return next == '=' ? c + "=" : c.ToString();

            case '&':
            case '|':
                if (next == c)
                {
                    return c.ToString() + c;
                }

                throw new TraceValueExpressionParseException($"Bitwise operator '{c}' is not supported. Use '{c}{c}' for a logical operation.", i);

            case '?':
                if (next == '?')
                {
                    return i + 2 < expression.Length && expression[i + 2] == '=' ? "??=" : "??";
                }

                // a?.5:1 is the conditional operator (decided the same as C#: if a digit follows '?.', it is not null-conditional).
                if (next == '.' && !(i + 2 < expression.Length && char.IsDigit(expression[i + 2])))
                {
                    return "?.";
                }

                return next == '[' ? "?[" : "?";

            case '^':
            case '~':
                throw new TraceValueExpressionParseException($"Bitwise operator '{c}' is not supported.", i);

            case '{':
            case '}':
                throw new TraceValueExpressionParseException("Braces are not supported (patterns, initializers and statement lambdas).", i);

            case '$':
                throw new TraceValueExpressionParseException("String interpolation is not supported. Use '+' to concatenate.", i);

            default:
                throw new TraceValueExpressionParseException($"Unexpected character '{c}'.", i);
        }
    }

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static Token ReadIdentifier(string expression, ref int i)
    {
        var start = i;
        var verbatim = expression[i] == '@';
        if (verbatim)
        {
            i++;
        }

        var nameStart = i;
        while (i < expression.Length && IsIdentifierPart(expression[i]))
        {
            i++;
        }

        var name = expression.Substring(nameStart, i - nameStart);
        switch (name)
        {
            case "true":
            case "false":
                return verbatim
                    ? new Token(TokenKind.Identifier, name, start)
                    : new Token(TokenKind.Literal, name, start, name == "true", typeof(bool));
            case "null":
                return verbatim
                    ? new Token(TokenKind.Identifier, name, start)
                    : new Token(TokenKind.Literal, name, start);
            case "new":
            case "is":
                return verbatim
                    ? new Token(TokenKind.Identifier, name, start)
                    : new Token(TokenKind.Keyword, name, start);
            default:
                return new Token(TokenKind.Identifier, name, start);
        }
    }

    private static Token ReadNumber(string expression, ref int i)
    {
        var start = i;

        if (expression[i] == '0' && i + 1 < expression.Length && (expression[i + 1] is 'x' or 'X' or 'b' or 'B'))
        {
            var isHex = expression[i + 1] is 'x' or 'X';
            i += 2;
            var digits = ReadDigits(expression, ref i, isHex ? IsHexDigit : IsBinaryDigit);
            if (digits.Length == 0)
            {
                throw new TraceValueExpressionParseException("Invalid numeric literal.", start);
            }

            var magnitude = BigInteger.Zero;
            foreach (var digit in digits)
            {
                magnitude = magnitude * (isHex ? 16 : 2) + HexValue(digit);
            }

            return IntegerToken(expression, ref i, start, magnitude);
        }

        var integerPart = ReadDigits(expression, ref i, char.IsDigit);
        var isReal = false;
        var text = new StringBuilder(integerPart);

        if (i + 1 < expression.Length && expression[i] == '.' && char.IsDigit(expression[i + 1]))
        {
            isReal = true;
            i++;
            text.Append('.').Append(ReadDigits(expression, ref i, char.IsDigit));
        }

        if (i < expression.Length && (expression[i] is 'e' or 'E'))
        {
            isReal = true;
            text.Append('e');
            i++;
            if (i < expression.Length && (expression[i] is '+' or '-'))
            {
                text.Append(expression[i]);
                i++;
            }

            var exponent = ReadDigits(expression, ref i, char.IsDigit);
            if (exponent.Length == 0)
            {
                throw new TraceValueExpressionParseException("Invalid numeric literal: missing exponent digits.", start);
            }

            text.Append(exponent);
        }

        var realSuffix = i < expression.Length ? char.ToLowerInvariant(expression[i]) : '\0';
        if (realSuffix is 'f' or 'd' or 'm')
        {
            i++;
            EnsureLiteralEnds(expression, i, start);
            return RealToken(expression, start, i, text.ToString(), realSuffix);
        }

        if (isReal)
        {
            EnsureLiteralEnds(expression, i, start);
            return RealToken(expression, start, i, text.ToString(), 'd');
        }

        return IntegerToken(expression, ref i, start, BigInteger.Parse(integerPart, CultureInfo.InvariantCulture));
    }

    private static string ReadDigits(string expression, ref int i, Func<char, bool> isDigit)
    {
        var digits = new StringBuilder();
        while (i < expression.Length && (isDigit(expression[i]) || (expression[i] == '_' && digits.Length > 0)))
        {
            if (expression[i] != '_')
            {
                digits.Append(expression[i]);
            }

            i++;
        }

        return digits.ToString();
    }

    private static bool IsHexDigit(char c) => char.IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool IsBinaryDigit(char c) => c == '0' || c == '1';

    private static int HexValue(char c) => char.IsDigit(c) ? c - '0' : char.ToLowerInvariant(c) - 'a' + 10;

    /// <summary>Decides the type of an integer literal by the C# rules (without a suffix, the first type that fits in int → uint → long → ulong).</summary>
    private static Token IntegerToken(string expression, ref int i, int start, BigInteger value)
    {
        var hasUnsigned = false;
        var hasLong = false;
        while (i < expression.Length)
        {
            var suffix = char.ToLowerInvariant(expression[i]);
            if (suffix == 'u' && !hasUnsigned)
            {
                hasUnsigned = true;
            }
            else if (suffix == 'l' && !hasLong)
            {
                hasLong = true;
            }
            else
            {
                break;
            }

            i++;
        }

        EnsureLiteralEnds(expression, i, start);
        var text = expression.Substring(start, i - start);

        if (!hasUnsigned && !hasLong && value <= int.MaxValue)
        {
            return new Token(TokenKind.Literal, text, start, (int)value, typeof(int));
        }

        if (!hasLong && value <= uint.MaxValue)
        {
            return new Token(TokenKind.Literal, text, start, (uint)value, typeof(uint));
        }

        if (!hasUnsigned && value <= long.MaxValue)
        {
            return new Token(TokenKind.Literal, text, start, (long)value, typeof(long));
        }

        if (value <= ulong.MaxValue)
        {
            return new Token(TokenKind.Literal, text, start, (ulong)value, typeof(ulong));
        }

        throw new TraceValueExpressionParseException("Integral constant is too large.", start);
    }

    private static Token RealToken(string expression, int start, int end, string text, char suffix)
    {
        var tokenText = expression.Substring(start, end - start);
        switch (suffix)
        {
            case 'f':
                return new Token(TokenKind.Literal, tokenText, start, float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), typeof(float));
            case 'm':
                return new Token(TokenKind.Literal, tokenText, start, decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), typeof(decimal));
            default:
                return new Token(TokenKind.Literal, tokenText, start, double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), typeof(double));
        }
    }

    // A form where identifier characters follow immediately after a literal, such as 1u2, is an error in C# too.
    private static void EnsureLiteralEnds(string expression, int i, int start)
    {
        if (i < expression.Length && IsIdentifierPart(expression[i]))
        {
            throw new TraceValueExpressionParseException("Invalid numeric literal.", start);
        }
    }

    private static Token ReadString(string expression, ref int i)
    {
        var start = i;
        i++;
        var value = new StringBuilder();

        while (true)
        {
            if (i >= expression.Length)
            {
                throw new TraceValueExpressionParseException("Unterminated string literal.", start);
            }

            var c = expression[i];
            if (c == '"')
            {
                i++;
                break;
            }

            if (c == '\\')
            {
                value.Append(ReadEscape(expression, ref i));
                continue;
            }

            value.Append(c);
            i++;
        }

        return new Token(TokenKind.Literal, expression.Substring(start, i - start), start, value.ToString(), typeof(string));
    }

    private static Token ReadChar(string expression, ref int i)
    {
        var start = i;
        i++;
        if (i >= expression.Length || expression[i] == '\'')
        {
            throw new TraceValueExpressionParseException("Empty or unterminated character literal.", start);
        }

        var value = expression[i] == '\\' ? ReadEscape(expression, ref i) : expression[i++].ToString();
        if (value.Length != 1 || i >= expression.Length || expression[i] != '\'')
        {
            throw new TraceValueExpressionParseException("Character literal must contain exactly one character.", start);
        }

        i++;
        return new Token(TokenKind.Literal, expression.Substring(start, i - start), start, value[0], typeof(char));
    }

    private static string ReadEscape(string expression, ref int i)
    {
        var start = i;
        i++;
        if (i >= expression.Length)
        {
            throw new TraceValueExpressionParseException("Unterminated escape sequence.", start);
        }

        var c = expression[i];
        i++;
        switch (c)
        {
            case '\'': return "'";
            case '"': return "\"";
            case '\\': return "\\";
            case '0': return "\0";
            case 'a': return "\a";
            case 'b': return "\b";
            case 'f': return "\f";
            case 'n': return "\n";
            case 'r': return "\r";
            case 't': return "\t";
            case 'v': return "\v";
            // \u is one UTF-16 code unit (as in C#, a lone surrogate can also be written).
            case 'u': return ((char)ReadHexCodePoint(expression, ref i, start, 4, 4)).ToString();
            case 'U': return char.ConvertFromUtf32(ReadHexCodePoint(expression, ref i, start, 8, 8));
            case 'x': return ((char)ReadHexCodePoint(expression, ref i, start, 1, 4)).ToString();
            default:
                throw new TraceValueExpressionParseException($"Unrecognized escape sequence '\\{c}'.", start);
        }
    }

    private static int ReadHexCodePoint(string expression, ref int i, int start, int minDigits, int maxDigits)
    {
        var digitStart = i;
        while (i < expression.Length && i - digitStart < maxDigits && IsHexDigit(expression[i]))
        {
            i++;
        }

        if (i - digitStart < minDigits)
        {
            throw new TraceValueExpressionParseException("Invalid escape sequence.", start);
        }

        var value = int.Parse(expression.Substring(digitStart, i - digitStart), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (value > 0x10FFFF || (value >= 0xD800 && value <= 0xDFFF && maxDigits == 8))
        {
            throw new TraceValueExpressionParseException("Invalid escape sequence.", start);
        }

        return value;
    }
}
