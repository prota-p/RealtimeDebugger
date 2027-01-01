namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Checks by its text whether an expression has the "traversal shape" (only variables, <c>.member</c>, literal indexes, elements referred to by order, and casts. Contains no other calls, operators, or <c>new</c>).
/// </summary>
/// <remarks>
/// Expressions the UI built from strings sent by the debuggee (names in the value tree, cast type names) go through this before being saved to the configuration
/// (<c>fake-debuggee</c> in threat-model.md: a fake debuggee can write anything in a name). An expression parser is not brought in.
/// Only the forms that the instrumentation sends in the value tree are accepted, and the only whitespace is one space after a type argument separator or an index separator.
/// The only calls are the two texts for elements referred to by order (<c>.ElementAt(2)</c>, <c>.Cast&lt;object&gt;().ElementAt(2)</c>).
/// </remarks>
internal static class TraversalExpressionShape
{
    public static bool IsTraversal(string expression) => TryGetRoot(expression, out _, out _);

    /// <summary>If it has the traversal shape, returns the position and length of the root variable (the name where the traversal starts). For an expression wrapped in casts, the innermost name.</summary>
    public static bool TryGetRoot(string expression, out int start, out int length)
    {
        var reader = new Reader(expression);
        var ok = reader.Traversal() && reader.AtEnd;
        start = ok ? reader.RootStart : 0;
        length = ok ? reader.RootLength : 0;
        return ok;
    }

    /// <summary>Whether it is the name of a single variable (a C# identifier).</summary>
    public static bool IsVariableName(string name)
    {
        var reader = new Reader(name);
        return reader.Identifier() && reader.AtEnd;
    }

    private ref struct Reader(string text)
    {
        // The limit on nested casts. Expressions sent by the instrumentation have one level per parent, and even a deep value tree does not reach it.
        private const int MaxDepth = 64;

        private readonly ReadOnlySpan<char> _text = text;
        private int _position;
        private int _depth;

        public readonly bool AtEnd => _position == _text.Length;

        public int RootStart { get; private set; }

        public int RootLength { get; private set; }

        // traversal := primary ('.' (position | identifier) | '[' literal (',' literal)* ']')*
        public bool Traversal()
        {
            if (!Primary())
            {
                return false;
            }

            while (!AtEnd)
            {
                if (Take('.'))
                {
                    if (!Position() && !Identifier())
                    {
                        return false;
                    }
                }
                else if (Take('['))
                {
                    if (!Literal())
                    {
                        return false;
                    }

                    while (Take(','))
                    {
                        Take(' ');
                        if (!Literal())
                        {
                            return false;
                        }
                    }

                    if (!Take(']'))
                    {
                        return false;
                    }
                }
                else
                {
                    return true;
                }
            }

            return true;
        }

        // position := ('Cast<object>().')? 'ElementAt(' digits ')' (the name the instrumentation gives to an element of a sequence without an indexer)
        private bool Position()
        {
            var mark = _position;
            Literally("Cast<object>().");
            if (Literally("ElementAt(") && Digits() && Take(')'))
            {
                return true;
            }

            _position = mark;
            return false;
        }

        private bool Literally(string text)
        {
            if (!_text[_position..].StartsWith(text, StringComparison.Ordinal))
            {
                return false;
            }

            return Skip(text.Length);
        }

        private bool Digits()
        {
            var start = _position;
            while (char.IsAsciiDigit(Peek(0)))
            {
                _position++;
            }

            return _position > start;
        }

        // primary := identifier | '((' (type | string) ')' traversal ')'
        private bool Primary()
        {
            if (!(Peek(0) == '(' && Peek(1) == '('))
            {
                // Names inside types are read by Type(), so only one name per expression (the root) passes here.
                RootStart = _position;
                var isName = Identifier();
                RootLength = _position - RootStart;
                return isName;
            }

            if (++_depth > MaxDepth)
            {
                return false;
            }

            _position += 2;
            var closed = (Peek(0) == '"' ? StringLiteral() : Type()) && Take(')') && Traversal() && Take(')');
            _depth--;
            return closed;
        }

        public bool Identifier()
        {
            Take('@');
            if (!(char.IsLetter(Peek(0)) || Peek(0) == '_'))
            {
                return false;
            }

            while (char.IsLetterOrDigit(Peek(0)) || Peek(0) == '_')
            {
                _position++;
            }

            return true;
        }

        // type := segment ('.' segment)* ('[' ','* ']')*   segment := identifier ('<' type (',' type)* '>')?
        private bool Type()
        {
            if (++_depth > MaxDepth)
            {
                return false;
            }

            var ok = TypeCore();
            _depth--;
            return ok;
        }

        private bool TypeCore()
        {
            do
            {
                if (!Identifier())
                {
                    return false;
                }

                if (Take('<'))
                {
                    do
                    {
                        Take(' ');
                        if (!Type())
                        {
                            return false;
                        }
                    }
                    while (Take(','));

                    if (!Take('>'))
                    {
                        return false;
                    }
                }
            }
            while (Take('.'));

            while (Peek(0) == '[' && (Peek(1) == ']' || Peek(1) == ','))
            {
                _position++;
                while (Take(','))
                {
                }

                if (!Take(']'))
                {
                    return false;
                }
            }

            return true;
        }

        // literal := digits ('u' | 'L' | 'ul')? | string | character | true | false (the form the instrumentation writes in indexes. It does not write escapes or negative numbers)
        private bool Literal()
        {
            if (Peek(0) == '"')
            {
                return StringLiteral();
            }

            if (Peek(0) == '\'')
            {
                return IsPlain(Peek(1)) && Peek(1) != '\'' && Peek(2) == '\'' && Skip(3);
            }

            if (char.IsAsciiDigit(Peek(0)))
            {
                while (char.IsAsciiDigit(Peek(0)))
                {
                    _position++;
                }

                if (Take('u'))
                {
                    Take('l');
                }
                else
                {
                    Take('L');
                }

                return true;
            }

            return Word("true") || Word("false");
        }

        private bool StringLiteral()
        {
            _position++;
            while (!AtEnd && Peek(0) != '"')
            {
                if (!IsPlain(Peek(0)))
                {
                    return false;
                }

                _position++;
            }

            return Take('"');
        }

        private static bool IsPlain(char character) => character != '\\' && character != '\0' && !char.IsControl(character);

        private bool Word(string word)
        {
            if (!_text[_position..].StartsWith(word, StringComparison.Ordinal) || char.IsLetterOrDigit(Peek(word.Length)) || Peek(word.Length) == '_')
            {
                return false;
            }

            return Skip(word.Length);
        }

        private readonly char Peek(int offset) => _position + offset < _text.Length ? _text[_position + offset] : '\0';

        private bool Take(char expected)
        {
            if (Peek(0) != expected || AtEnd)
            {
                return false;
            }

            _position++;
            return true;
        }

        private bool Skip(int count)
        {
            _position += count;
            return true;
        }
    }
}
