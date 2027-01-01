using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace RealtimeDebugger.Instrumentation.Domain.Services;

/// <summary>Converts the expression string of a Trace Value Expression to a BCL LambdaExpression under a set of typed parameters. The grammar is a subset of C#, built with lexical analysis + recursive descent. Stateless.</summary>
/// <remarks>
/// For the accepted expressions and how to write types, see observation-values.md「Watch Expression による変数展開」; for the grammar, <see cref="Parse"/>.
/// If the inside of parentheses has the shape of a type and what immediately follows <c>)</c> starts an expression (identifier, literal, <c>(</c>, <c>new</c>, <c>!</c>), it is a cast (decided the same as C#).
/// For the type rules of operators, see <see cref="TraceValueExpressionOperators"/>.
/// The failure returned is the first one met in reading order, with its kind (tokens are also read only as needed). What the expression does is not validated (side effects are the responsibility of whoever wrote the expression).
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TraceValueExpressionParser
{
    /// <summary>Parses an expression string. parameters are the variables in the statement scope (from the Instrumentation Map), unresolvedVariables are the variables whose type could not be resolved (name → reason), and typeNames resolves the type names of <c>new</c> and casts.</summary>
    /// <remarks>
    /// <code>
    /// expr := bin ('??' expr)? ('?' expr ':' expr | assign expr)?
    /// bin := unary (op unary | 'is' 'not'? ('null' | type))*
    /// unary := ('-'|'+'|'!'|step) unary | '(' (type|string) ')' unary | prim post* step?
    /// prim := name | type '.' member | literal | 'new' type call | '(' expr ')'
    /// post := ('.'|'?.') member | ('['|'?[') args ']' | call
    /// member := name targs? call?
    /// call := '(' (expr | lambda)* ')'
    /// lambda := (name | '(' names ')') '=&gt;' expr
    /// type := seg ('.' seg)* ('[' ','* ']')*
    /// seg := name targs?
    /// </code>
    /// </remarks>
    /// <exception cref="TraceValueExpressionParseException">Failure to parse or bind (the kind is Status).</exception>
    public static LambdaExpression Parse(
        string expression,
        IReadOnlyList<ParameterExpression> parameters,
        IReadOnlyDictionary<string, string> unresolvedVariables,
        IClrTypeNameResolver typeNames)
    {
        if (expression == null)
        {
            throw new ArgumentNullException(nameof(expression));
        }

        if (parameters == null)
        {
            throw new ArgumentNullException(nameof(parameters));
        }

        if (unresolvedVariables == null)
        {
            throw new ArgumentNullException(nameof(unresolvedVariables));
        }

        if (typeNames == null)
        {
            throw new ArgumentNullException(nameof(typeNames));
        }

        using var tokens = TraceValueExpressionLexer.Tokenize(expression).GetEnumerator();
        var body = new Parser(tokens, parameters, unresolvedVariables, typeNames).ParseWhole();
        return Expression.Lambda(body, parameters);
    }

    // C# type keywords. Looked up only at type positions (new and casts).
    private static readonly Dictionary<string, Type> KeywordTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["bool"] = typeof(bool),
        ["byte"] = typeof(byte),
        ["sbyte"] = typeof(sbyte),
        ["char"] = typeof(char),
        ["decimal"] = typeof(decimal),
        ["double"] = typeof(double),
        ["float"] = typeof(float),
        ["int"] = typeof(int),
        ["uint"] = typeof(uint),
        ["nint"] = typeof(IntPtr),
        ["nuint"] = typeof(UIntPtr),
        ["long"] = typeof(long),
        ["ulong"] = typeof(ulong),
        ["short"] = typeof(short),
        ["ushort"] = typeof(ushort),
        ["object"] = typeof(object),
        ["string"] = typeof(string),
    };

    private sealed class Parser
    {
        private readonly IEnumerator<TraceValueExpressionLexer.Token> _tokens;
        private readonly IReadOnlyList<ParameterExpression> _parameters;
        private readonly IReadOnlyDictionary<string, string> _unresolvedVariables;
        private readonly IClrTypeNameResolver _typeNames;

        public Parser(
            IEnumerator<TraceValueExpressionLexer.Token> tokens,
            IReadOnlyList<ParameterExpression> parameters,
            IReadOnlyDictionary<string, string> unresolvedVariables,
            IClrTypeNameResolver typeNames)
        {
            _tokens = tokens;
            _parameters = parameters;
            _unresolvedVariables = unresolvedVariables;
            _typeNames = typeNames;
            Advance();
        }

        // Remember the tokens read. Whether the inside of parentheses is a cast type or an expression is not decided until reading ahead, so go back to the mark (_index) and read again.
        private readonly List<TraceValueExpressionLexer.Token> _read = new List<TraceValueExpressionLexer.Token>();
        private int _index = -1;
        private TraceValueExpressionParseException? _lexError;

        private TraceValueExpressionLexer.Token Current => _read[_index];

        // The tokens end with one End at the end. Nothing past End is read.
        private void Advance()
        {
            if (_index + 1 < _read.Count)
            {
                _index++;
                return;
            }

            // A lexical error ends the enumeration, so it appears only once. When going back and reading again, return the same error at the same place.
            if (_lexError != null)
            {
                throw _lexError;
            }

            try
            {
                _tokens.MoveNext();
            }
            catch (TraceValueExpressionParseException ex)
            {
                _lexError = ex;
                throw;
            }

            _read.Add(_tokens.Current);
            _index++;
        }

        /// <summary>Advances by one during lookahead. On a lexical error, does not advance and returns false (the error appears at the same place when reading again).</summary>
        private bool TryAdvance()
        {
            try
            {
                Advance();
                return true;
            }
#pragma warning disable RTD1801 // No fact is discarded: Advance remembers the lexical error and throws it when the second reading comes to the same place.
            catch (TraceValueExpressionParseException)
            {
                return false;
            }
#pragma warning restore RTD1801
        }

        public Expression ParseWhole()
        {
            if (Current.Kind == TraceValueExpressionLexer.TokenKind.End)
            {
                throw new TraceValueExpressionParseException("Expression is empty.", Current.Position);
            }

            var body = ParseExpression();
            if (Current.Kind != TraceValueExpressionLexer.TokenKind.End)
            {
                throw new TraceValueExpressionParseException($"Unexpected '{Current.Text}'.", Current.Position);
            }

            return body;
        }

        // Precedence of binary operators (weakest first). The same level is left-associative.
        private static readonly string[][] BinaryLevels =
        [
            ["||"],
            ["&&"],
            ["==", "!="],
            ["<", ">", "<=", ">="],
            ["+", "-"],
            ["*", "/", "%"],
        ];

        private const int RelationalLevel = 3;

        private Expression ParseExpression()
        {
            var condition = ParseCoalesce();
            if (Current.Kind == TraceValueExpressionLexer.TokenKind.Punctuation && TraceValueExpressionAssignments.IsAssignmentOperator(Current.Text))
            {
                // Assignment is the weakest and right-associative. Check that the left side is an assignable location before reading the right side (return the first error in reading order).
                var assign = Current;
                TraceValueExpressionAssignments.RequireAssignable(condition, assign.Position);
                Advance();
                return TraceValueExpressionAssignments.Assign(assign.Text, condition, ParseExpression(), assign.Position);
            }

            if (!Current.IsOperator("?"))
            {
                return condition;
            }

            var question = Current;
            Advance();
            var whenTrue = ParseExpression();
            Expect(':');
            var whenFalse = ParseExpression();
            return TraceValueExpressionOperators.Conditional(condition, whenTrue, whenFalse, question.Position);
        }

        private Expression ParseCoalesce()
        {
            var left = ParseBinary(0);
            if (!Current.IsOperator("??"))
            {
                return left;
            }

            var op = Current;
            Advance();
            return TraceValueExpressionOperators.Coalesce(left, ParseCoalesce(), op.Position);
        }

        private Expression ParseBinary(int level)
        {
            if (level == BinaryLevels.Length)
            {
                return ParseUnary();
            }

            var left = ParseBinary(level + 1);
            while (true)
            {
                var op = Current;
                if (level == RelationalLevel && op.IsKeyword("is"))
                {
                    left = ParseIs(left);
                    continue;
                }

                if (op.Kind != TraceValueExpressionLexer.TokenKind.Punctuation || Array.IndexOf(BinaryLevels[level], op.Text) < 0)
                {
                    return left;
                }

                Advance();
                left = TraceValueExpressionOperators.Binary(op.Text, left, ParseBinary(level + 1), op.Position);
            }
        }

        /// <summary>Reads what follows <c>is</c>: <c>null</c> or a type, both of which can be preceded by <c>not</c>.</summary>
        private Expression ParseIs(Expression operand)
        {
            var isToken = Current;
            Advance();
            var negated = Current.Kind == TraceValueExpressionLexer.TokenKind.Identifier && Current.Text == "not";
            if (negated)
            {
                Advance();
            }

            if (Current.Kind == TraceValueExpressionLexer.TokenKind.Literal && Current.LiteralType == null)
            {
                Advance();
                return TraceValueExpressionOperators.IsNull(operand, negated, isToken.Position);
            }

            if (Current.Kind != TraceValueExpressionLexer.TokenKind.Identifier)
            {
                throw new TraceValueExpressionParseException(
                    "Expected a type name or 'null' after 'is'. Other patterns are not supported.", Current.Position);
            }

            var typeName = Current;
            Advance();
            var type = ResolveType(ParseTypeRest(new List<TypeSegment> { new TypeSegment(typeName) }), inCast: true);
            return TraceValueExpressionOperators.IsType(operand, type, negated);
        }

        private Expression ParseUnary()
        {
            // Nesting of parentheses, unary operators, and arguments all goes through here. Reject before the recursion exhausts the stack (StackOverflow cannot be caught, and the process goes down).
            if (_depth >= MaxNestingDepth)
            {
                throw new TraceValueExpressionParseException($"Expression is nested too deeply (the limit is {MaxNestingDepth} levels).", Current.Position);
            }

            _depth++;
            try
            {
                return ParseUnaryCore();
            }
            finally
            {
                _depth--;
            }
        }

        private const int MaxNestingDepth = 64;

        private int _depth;

        private Expression ParseUnaryCore()
        {
            var token = Current;
            if (token.IsOperator("-") || token.IsOperator("+") || token.IsOperator("!"))
            {
                Advance();
                return TraceValueExpressionOperators.Unary(token.Text, ParseUnary(), token.Position);
            }

            if (token.IsOperator("++") || token.IsOperator("--"))
            {
                Advance();
                return TraceValueExpressionAssignments.Step(token.Text, postfix: false, ParseUnary(), token.Position);
            }

            if (token.IsPunctuation('(') && TryParseCast(token, out var cast))
            {
                return cast;
            }

            return ParsePostfix(ParsePrimary());
        }

        /// <summary>Reads from <c>?.</c> or <c>?[</c> to the end of the chain. If the left side is null, the whole chain is skipped and the result is null (a value type result becomes T?).</summary>
        private Expression ParseNullConditional(Expression expression)
        {
            var op = Current;
            var type = expression.Type;
            var underlying = Nullable.GetUnderlyingType(type);
            if (ImplicitConversion.IsNullLiteral(expression) || (type.IsValueType && underlying == null))
            {
                throw new TraceValueExpressionParseException(
                    $"Operator '?' cannot be applied to an operand of type '{TraceValueExpressionOperators.Describe(expression)}'.", op.Position);
            }

            // Evaluate the left side only once (never run the getter twice).
            var receiver = Expression.Variable(type, "receiver");
            Expression target = underlying != null ? Expression.Property(receiver, "Value") : receiver;
            Advance();
            Expression access;
            if (op.IsOperator("?."))
            {
                RequireIdentifier("member name after '?.'");
                access = ParseMemberOrCall(target, target.Type);
            }
            else
            {
                access = BindIndex(target, ParseArguments(']'), op);
                Advance();
            }

            var rest = ParsePostfix(access);
            Expression isNotNull = underlying != null
                ? Expression.Property(receiver, "HasValue")
                : Expression.ReferenceNotEqual(receiver, Expression.Constant(null, type));
            if (rest.Type == typeof(void))
            {
                // A call that returns no value (x?.Clear()): only call it if not null.
                return Expression.Block(typeof(void), [receiver], Expression.Assign(receiver, expression), Expression.IfThen(isNotNull, rest));
            }

            var resultType = rest.Type.IsValueType && Nullable.GetUnderlyingType(rest.Type) == null
                ? typeof(Nullable<>).MakeGenericType(rest.Type)
                : rest.Type;
            return Expression.Block(
                resultType,
                [receiver],
                Expression.Assign(receiver, expression),
                Expression.Condition(isNotNull, rest.Type == resultType ? rest : Expression.Convert(rest, resultType), Expression.Default(resultType), resultType));
        }

        /// <summary>
        /// Binds what follows <c>.</c> (the current token is the name) as a member or a call. Stops at the token after what was read.
        /// If instance is null, a static member of type.
        /// </summary>
        private Expression ParseMemberOrCall(Expression? instance, Type type)
        {
            var name = Current;
            if (!TryAdvance())
            {
                // Return the failure to bind the member (earlier in reading order) before the error of the token that follows.
                BindMember(instance, type, name);
                Advance();
            }

            var typeArguments = Current.IsPunctuation('<') ? TryParseMethodTypeArguments() : null;
            // If there is no method of the same name and there is a member, read it as a member (the '(' that follows is a delegate call, or an error of a value that cannot be called).
            if (!Current.IsPunctuation('(') || (typeArguments == null && !HasMethod(instance, type, name.Text) && ReadsAsValueMember(instance, type, name.Text)))
            {
                return BindMember(instance, type, name);
            }

            Advance();
            var arguments = ParseCallArguments(instance, type, name.Text, typeArguments);
            var call = TraceValueExpressionCalls.Call(instance, type, name.Text, typeArguments, arguments, name.Position);
            Advance();
            return call;
        }

        private static bool HasMethod(Expression? instance, Type type, string name) =>
            instance == null ? TraceValueExpressionCalls.HasStaticMethod(type, name) : TraceValueExpressionCalls.HasInstanceMethod(type, name);

        /// <summary>
        /// Whether to read name as a member when <c>(</c> follows it and there is no method of the same name.
        /// If the member is a value that cannot be called (<c>list.Count</c> is a number) and there is an extension method of the same name, it is read as a call to the extension (the same as C#).
        /// </summary>
        private static bool ReadsAsValueMember(Expression? instance, Type type, string name)
        {
            if (instance == null)
            {
                return type.GetMember(name, MemberTypes.Field | MemberTypes.Property, StaticMembers).Length > 0;
            }

            var member = InspectableMemberCatalog.Find(type, name);
            return member != null && (typeof(Delegate).IsAssignableFrom(member.MemberType) || !TraceValueExpressionCalls.IsExtensionName(name));
        }

        /// <summary>Reads the arguments of a call, from after <c>(</c>. The closing symbol is only checked, not read past. Lambdas can be written as arguments.</summary>
        private List<Expression> ParseCallArguments(Expression? instance, Type type, string name, List<Type>? typeArguments)
        {
            var arguments = new List<Expression>();
            if (Current.IsPunctuation(')'))
            {
                return arguments;
            }

            while (true)
            {
                arguments.Add(IsLambdaStart() ? ParseLambda(instance, type, name, typeArguments, arguments) : ParseExpression());
                if (Current.IsPunctuation(','))
                {
                    Advance();
                    continue;
                }

                if (!Current.IsPunctuation(')'))
                {
                    throw ExpectedButFound(')');
                }

                return arguments;
            }
        }

        /// <summary>Whether a lambda starts at the current token (<c>x =&gt;</c>, <c>(x, y) =&gt;</c>, <c>() =&gt;</c>). Does not read on.</summary>
        private bool IsLambdaStart()
        {
            var mark = _index;
            var isLambda = false;
            if (Current.Kind == TraceValueExpressionLexer.TokenKind.Identifier)
            {
                isLambda = TryAdvance() && Current.IsOperator("=>");
            }
            else if (Current.IsPunctuation('(') && TryAdvance())
            {
                if (Current.IsPunctuation(')'))
                {
                    isLambda = TryAdvance() && Current.IsOperator("=>");
                }
                else
                {
                    while (Current.Kind == TraceValueExpressionLexer.TokenKind.Identifier && TryAdvance())
                    {
                        if (Current.IsPunctuation(','))
                        {
                            if (!TryAdvance())
                            {
                                break;
                            }

                            continue;
                        }

                        isLambda = Current.IsPunctuation(')') && TryAdvance() && Current.IsOperator("=>");
                        break;
                    }
                }
            }

            _index = mark;
            return isLambda;
        }

        // Lambda parameters (inner ones come later). For the same name, the inner one wins.
        private readonly List<ParameterExpression> _lambdaParameters = new List<ParameterExpression>();

        // Number of times a body was bound. Nesting lambdas that have two or more combinations of parameter types multiplies it, so reject at a limit.
        private int _lambdaBodies;

        private const int MaxLambdaBodies = 256;

        /// <summary>
        /// Reads a lambda argument. The parameter types are decided by the receiving delegate, so the body is bound for each candidate combination of types and held.
        /// Which method it is passed to (which combination is used) is decided by the binding of the call after all arguments are present.
        /// </summary>
        private Expression ParseLambda(Expression? instance, Type type, string name, List<Type>? typeArguments, List<Expression> argumentsSoFar)
        {
            var start = Current;
            var names = new List<string>();
            if (Current.Kind == TraceValueExpressionLexer.TokenKind.Identifier)
            {
                names.Add(Current.Text);
                Advance();
            }
            else
            {
                Advance();
                while (!Current.IsPunctuation(')'))
                {
                    if (names.Contains(Current.Text))
                    {
                        throw new TraceValueExpressionParseException($"The lambda parameter name '{Current.Text}' is used more than once.", Current.Position);
                    }

                    names.Add(Current.Text);
                    Advance();
                    if (Current.IsPunctuation(','))
                    {
                        Advance();
                    }
                }

                Advance();
            }

            Advance();
            var bodyMark = _index;
            var candidates = TraceValueExpressionCalls.LambdaParameterTypes(instance, type, name, typeArguments, argumentsSoFar, names.Count);
            if (candidates.Count == 0)
            {
                throw new TraceValueExpressionParseException(
                    $"The parameter types of this lambda cannot be determined: no '{name}' takes a delegate with {names.Count} parameter(s) at this position whose types are fixed by the receiver, the arguments to its left, or written type arguments.",
                    start.Position);
            }

            var lambda = new TraceValueLambdaArgument(names.Count, start.Position);
            TraceValueExpressionParseException? firstFailure = null;
            var end = -1;
            foreach (var types in candidates)
            {
                if (++_lambdaBodies > MaxLambdaBodies)
                {
                    throw new TraceValueExpressionParseException("Expression is too complex (too many lambda bodies to bind).", start.Position);
                }

                var parameters = new ParameterExpression[types.Length];
                for (var i = 0; i < types.Length; i++)
                {
                    parameters[i] = Expression.Parameter(types[i], names[i]);
                }

                _index = bodyMark;
                _lambdaParameters.AddRange(parameters);
                try
                {
                    lambda.Add(types, parameters, ParseExpression());
                    end = _index;
                }
#pragma warning disable RTD1801 // No fact is discarded: it just cannot be bound for this combination of types. If it cannot be for any combination, the first reason is thrown below.
                catch (TraceValueExpressionParseException ex)
                {
                    firstFailure ??= ex;
                }
#pragma warning restore RTD1801
                finally
                {
                    _lambdaParameters.RemoveRange(_lambdaParameters.Count - parameters.Length, parameters.Length);
                }
            }

            if (end < 0)
            {
                throw firstFailure!;
            }

            _index = end;
            return lambda;
        }

        /// <summary>Reads <c>&lt;type, …&gt;(</c> after a method name. If it does not have that form, goes back to the position of <c>&lt;</c> and returns null (it is read again as a comparison).</summary>
        private List<Type>? TryParseMethodTypeArguments()
        {
            var mark = _index;
            var syntaxes = new List<TypeSyntax>();
            var isTypeArguments = TryAdvance();
            while (isTypeArguments)
            {
                var syntax = ReadTypeSyntax();
                if (syntax == null)
                {
                    isTypeArguments = false;
                    break;
                }

                syntaxes.Add(syntax);
                if (Current.IsPunctuation(','))
                {
                    isTypeArguments = TryAdvance();
                    continue;
                }

                isTypeArguments = Current.IsPunctuation('>') && TryAdvance() && Current.IsPunctuation('(');
                break;
            }

            if (!isTypeArguments)
            {
                _index = mark;
                return null;
            }

            var types = new List<Type>(syntaxes.Count);
            foreach (var syntax in syntaxes)
            {
                types.Add(ResolveType(syntax, inCast: true));
            }

            return types;
        }

        /// <summary>
        /// An expression that starts with a name that is not a variable: as a type name written from the namespace, reads the shortest part that matches a type as the type, and the rest as static members.
        /// </summary>
        private Expression ParseTypeRooted(TraceValueExpressionLexer.Token first)
        {
            var names = new List<string> { first.Text };
            KeywordTypes.TryGetValue(first.Text, out var type);
            while (type == null)
            {
                type = _typeNames.ResolveQualified(names, new int[names.Count], out var ambiguous);
                if (ambiguous)
                {
                    throw new TraceValueExpressionParseException(
                        $"Type '{string.Join(".", names)}' is defined in more than one loaded assembly, so its static members cannot be reached.",
                        first.Position,
                        TraceValueExpressionCompilationStatus.TypeUnresolved);
                }

                if (type != null)
                {
                    break;
                }

                if (!TryAdvance() || !Current.IsPunctuation('.') || !TryAdvance() || Current.Kind != TraceValueExpressionLexer.TokenKind.Identifier)
                {
                    throw new TraceValueExpressionParseException(
                        names.Count == 1
                            ? $"'{first.Text}' is not a variable in scope."
                            : $"'{first.Text}' is not a variable in scope, and '{string.Join(".", names)}' does not start with a type name (write type names from the namespace).",
                        first.Position,
                        TraceValueExpressionCompilationStatus.UnknownVariable);
                }

                names.Add(Current.Text);
            }

            Advance();
            while (true)
            {
                if (!Current.IsPunctuation('.'))
                {
                    throw new TraceValueExpressionParseException(
                        $"'{type.Name}' is a type, not a value. Use 'new' to create an instance, or '.' to reach a static member.", first.Position);
                }

                Advance();
                var name = RequireIdentifier("member name after '.'");
                var nested = HasStaticMember(type, name.Text) ? null : type.GetNestedType(name.Text, BindingFlags.Public | BindingFlags.NonPublic);
                if (nested == null)
                {
                    return ParseMemberOrCall(null, type);
                }

                type = nested;
                Advance();
            }
        }

        private static bool HasStaticMember(Type type, string name) =>
            type.GetMember(name, MemberTypes.Field | MemberTypes.Property | MemberTypes.Method, StaticMembers).Length > 0;

        private const BindingFlags StaticMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        private Expression ParsePostfix(Expression expression)
        {
            while (true)
            {
                if (Current.IsOperator("?.") || Current.IsOperator("?["))
                {
                    return ParseNullConditional(expression);
                }

                // Bind before advancing to the next token (to return the first error in reading order; with lookahead, the error of a later token would come out first).
                if (Current.IsPunctuation('.'))
                {
                    Advance();
                    RequireIdentifier("member name after '.'");
                    expression = ParseMemberOrCall(expression, expression.Type);
                }
                else if (Current.IsPunctuation('['))
                {
                    var open = Current;
                    Advance();
                    var arguments = ParseArguments(']');
                    expression = BindIndex(expression, arguments, open);
                    Advance();
                }
                else if (Current.IsPunctuation('('))
                {
                    // '(' after a value is a delegate call (calls Invoke, as in C#).
                    var open = Current;
                    if (!typeof(Delegate).IsAssignableFrom(expression.Type))
                    {
                        throw new TraceValueExpressionParseException(
                            $"A value of type '{TraceValueExpressionOperators.Describe(expression)}' cannot be called like a method.", open.Position);
                    }

                    Advance();
                    var arguments = ParseCallArguments(expression, expression.Type, "Invoke", null);
                    expression = TraceValueExpressionCalls.Call(expression, expression.Type, "Invoke", null, arguments, open.Position);
                    Advance();
                }
                else if (Current.IsOperator("++") || Current.IsOperator("--"))
                {
                    // Postfix ++, --. The result is a value (not an assignable location), so neither . nor [ follows.
                    var step = Current;
                    var stepped = TraceValueExpressionAssignments.Step(step.Text, postfix: true, expression, step.Position);
                    Advance();
                    return stepped;
                }
                else
                {
                    return expression;
                }
            }
        }

        private Expression ParsePrimary()
        {
            var token = Current;
            if (IsLambdaStart())
            {
                throw new TraceValueExpressionParseException(
                    "A lambda is only accepted as an argument of a method call (where the method takes a delegate).", token.Position);
            }

            switch (token.Kind)
            {
                case TraceValueExpressionLexer.TokenKind.Literal:
                    Advance();
                    return token.LiteralType == null
                        ? Expression.Constant(null)
                        : Expression.Constant(token.LiteralValue, token.LiteralType);

                case TraceValueExpressionLexer.TokenKind.Identifier:
                    var variable = FindVariable(token);
                    if (variable == null)
                    {
                        return ParseTypeRooted(token);
                    }

                    Advance();
                    return variable;

                case TraceValueExpressionLexer.TokenKind.Keyword when token.IsKeyword("new"):
                    Advance();
                    return ParseNew(token);

                case TraceValueExpressionLexer.TokenKind.Punctuation when token.IsPunctuation('('):
                    Advance();
                    var inner = ParseExpression();
                    Expect(')');
                    return inner;

                case TraceValueExpressionLexer.TokenKind.End:
                    throw new TraceValueExpressionParseException("Unexpected end of expression.", token.Position);

                default:
                    throw new TraceValueExpressionParseException($"Unexpected '{token.Text}'.", token.Position);
            }
        }

        /// <summary>Reads the type name and arguments after <c>new</c>. The type name is read and resolved the same way as for casts (a CLR type name as a string is not accepted).</summary>
        private Expression ParseNew(TraceValueExpressionLexer.Token newToken)
        {
            var typeName = RequireIdentifier("type name after 'new'");
            Advance();
            var syntax = ParseTypeRest(new List<TypeSegment> { new TypeSegment(typeName) });
            if (syntax.Ranks.Count > 0)
            {
                throw new TraceValueExpressionParseException("Array creation is not supported.", newToken.Position);
            }

            var type = ResolveType(syntax, inCast: false);
            Expect('(');
            var arguments = Current.IsPunctuation(')') ? new List<Expression>() : ParseArguments(')');
            var created = BindNew(type, arguments, newToken);
            Advance();
            return created;
        }

        /// <summary>
        /// Tries to read a cast from <c>(</c>. If the inside has the shape of a type and what immediately follows <c>)</c> starts an expression, it is a cast (decided the same as C#).
        /// If not a cast, goes back to the position of <c>(</c> and returns false (the caller reads it again as a parenthesized expression).
        /// </summary>
        private bool TryParseCast(TraceValueExpressionLexer.Token open, out Expression cast)
        {
            var mark = _index;
            cast = null!;
            if (!TryAdvance())
            {
                _index = mark;
                return false;
            }

            if (Current.Kind == TraceValueExpressionLexer.TokenKind.Literal && Current.LiteralType == typeof(string))
            {
                // If what follows ("…") starts an expression, it is a cast with a CLR type name; otherwise it is a parenthesized string.
                var literal = Current;
                if (TryAdvance() && Current.IsPunctuation(')') && TryAdvance() && StartsOperand(afterKeywordType: false))
                {
                    var clrTypeName = (string)literal.LiteralValue!;
                    var target = _typeNames.Resolve(clrTypeName)
                        ?? throw new TraceValueExpressionParseException(
                            $"CLR type '{clrTypeName}' could not be resolved.", literal.Position, TraceValueExpressionCompilationStatus.TypeUnresolved);
                    cast = BindCast(target, ParseUnary(), open);
                    return true;
                }

                _index = mark;
                return false;
            }

            var syntax = ReadTypeSyntax();
            if (syntax != null)
            {
                // If there are type arguments or array ranks, the form cannot be read as an expression, so it is decided to be a type.
                if (syntax.Ranks.Count > 0 || syntax.HasTypeArguments)
                {
                    var target = ResolveType(syntax, inCast: true);
                    Expect(')');
                    if (!StartsOperand(afterKeywordType: true))
                    {
                        throw new TraceValueExpressionParseException("Expected an expression after the cast.", Current.Position);
                    }

                    cast = BindCast(target, ParseUnary(), open);
                    return true;
                }

                var isKeywordType = syntax.Segments.Count == 1 && KeywordTypes.ContainsKey(syntax.Segments[0].Name.Text);
                if (Current.IsPunctuation(')') && TryAdvance() && StartsOperand(isKeywordType))
                {
                    var target = ResolveType(syntax, inCast: true);
                    cast = BindCast(target, ParseUnary(), open);
                    return true;
                }
            }

            _index = mark;
            return false;
        }

        // How C# decides a cast: an identifier, literal, '(', new, or '!' immediately follows ')'. If the type is a keyword (such as int), it is a cast also before '-' '+' ((a) - b is subtraction, (int)-x is a cast).
        private bool StartsOperand(bool afterKeywordType) =>
            Current.Kind == TraceValueExpressionLexer.TokenKind.Identifier
            || Current.Kind == TraceValueExpressionLexer.TokenKind.Literal
            || Current.IsKeyword("new")
            || Current.IsPunctuation('(')
            || Current.IsOperator("!")
            || (afterKeywordType && (Current.IsOperator("-") || Current.IsOperator("+")));

        /// <summary>Reads as far as it can be read as the shape of a type (no binding). null if it does not have the shape of a type. A lexical error is also regarded as "not a type".</summary>
        private TypeSyntax? ReadTypeSyntax()
        {
            var segments = new List<TypeSegment>();
            while (true)
            {
                if (Current.Kind != TraceValueExpressionLexer.TokenKind.Identifier)
                {
                    return null;
                }

                var segment = new TypeSegment(Current);
                segments.Add(segment);
                if (!TryAdvance())
                {
                    return null;
                }

                if (Current.IsPunctuation('<'))
                {
                    if (!TryAdvance())
                    {
                        return null;
                    }

                    while (true)
                    {
                        var argument = ReadTypeSyntax();
                        if (argument == null)
                        {
                            return null;
                        }

                        segment.Arguments.Add(argument);
                        if (Current.IsPunctuation(','))
                        {
                            if (!TryAdvance())
                            {
                                return null;
                            }

                            continue;
                        }

                        if (!Current.IsPunctuation('>'))
                        {
                            return null;
                        }

                        if (!TryAdvance())
                        {
                            return null;
                        }

                        break;
                    }
                }

                if (!Current.IsPunctuation('.'))
                {
                    break;
                }

                if (!TryAdvance())
                {
                    return null;
                }

            }

            var ranks = new List<int>();
            while (Current.IsPunctuation('['))
            {
                if (!TryAdvance())
                {
                    return null;
                }

                var rank = 1;
                while (Current.IsPunctuation(','))
                {
                    rank++;
                    if (!TryAdvance())
                    {
                        return null;
                    }

                }

                if (!Current.IsPunctuation(']'))
                {
                    return null;
                }

                if (!TryAdvance())
                {
                    return null;
                }

                ranks.Add(rank);
            }

            return new TypeSyntax(segments, ranks);
        }

        /// <summary>Reads the rest of a type (the type arguments of the last segment, the following segments, array ranks).</summary>
        private TypeSyntax ParseTypeRest(List<TypeSegment> segments)
        {
            while (true)
            {
                if (Current.IsPunctuation('<'))
                {
                    Advance();
                    segments[segments.Count - 1].Arguments = ParseTypeArguments();
                }

                if (!Current.IsPunctuation('.'))
                {
                    break;
                }

                Advance();
                segments.Add(new TypeSegment(RequireIdentifier("type name after '.'")));
                Advance();
            }

            var ranks = new List<int>();
            ParseRanks(ranks);
            return new TypeSyntax(segments, ranks);
        }

        /// <summary>Reads the type arguments from after '&lt;' to '&gt;'.</summary>
        private List<TypeSyntax> ParseTypeArguments()
        {
            var arguments = new List<TypeSyntax>();
            while (true)
            {
                var name = RequireIdentifier("type argument");
                Advance();
                arguments.Add(ParseTypeRest(new List<TypeSegment> { new TypeSegment(name) }));
                if (Current.IsPunctuation(','))
                {
                    Advance();
                    continue;
                }

                Expect('>');
                return arguments;
            }
        }

        private void ParseRanks(List<int> ranks)
        {
            while (Current.IsPunctuation('['))
            {
                Advance();
                ranks.Add(ReadRank());
            }
        }

        /// <summary>Reads the rank specifier from after '[' to ']' (<c>[]</c> is 1, <c>[,]</c> is 2).</summary>
        private int ReadRank()
        {
            var rank = 1;
            while (Current.IsPunctuation(','))
            {
                rank++;
                Advance();
            }

            Expect(']');
            return rank;
        }

        /// <param name="inCast">Whether it is a cast type. Separates the guidance when several types have the same name (it can be written as a CLR type name in a string).</param>
        private Type ResolveType(TypeSyntax syntax, bool inCast)
        {
            var first = syntax.Segments[0];
            var type = syntax.Segments.Count == 1 && first.Arguments.Count == 0 && KeywordTypes.TryGetValue(first.Name.Text, out var keyword)
                ? keyword
                : ResolveNamedType(syntax.Segments, inCast);

            // int[][,] in C# is "an array of int[,]": the further right a rank is, the further inside it is.
            for (var i = syntax.Ranks.Count - 1; i >= 0; i--)
            {
                type = syntax.Ranks[i] == 1 ? type.MakeArrayType() : type.MakeArrayType(syntax.Ranks[i]);
            }

            return type;
        }

        private Type ResolveNamedType(List<TypeSegment> segments, bool inCast)
        {
            var names = new string[segments.Count];
            var arities = new int[segments.Count];
            for (var i = 0; i < segments.Count; i++)
            {
                names[i] = segments[i].Name.Text;
                arities[i] = segments[i].Arguments.Count;
            }

            var position = segments[0].Name.Position;
            var displayName = string.Join(".", names);
            var definition = _typeNames.ResolveQualified(names, arities, out var ambiguous)
                ?? throw new TraceValueExpressionParseException(
                    !ambiguous
                        ? $"Type '{displayName}' was not found in the loaded assemblies. Write the namespace-qualified name."
                        : inCast
                            ? $"Type '{displayName}' is defined in more than one loaded assembly. Write the CLR type name with its assembly as a string literal: (\"Namespace.Type, Assembly\")x."
                            : $"Type '{displayName}' is defined in more than one loaded assembly, so it cannot be created with 'new'.",
                    position,
                    TraceValueExpressionCompilationStatus.TypeUnresolved);

            var arguments = new List<Type>();
            foreach (var segment in segments)
            {
                foreach (var argument in segment.Arguments)
                {
                    arguments.Add(ResolveType(argument, inCast));
                }
            }

            if (arguments.Count == 0)
            {
                return definition;
            }

            try
            {
                return definition.MakeGenericType(arguments.ToArray());
            }
            catch (ArgumentException)
            {
                throw new TraceValueExpressionParseException($"The type arguments do not satisfy the constraints of '{displayName}'.", position);
            }
        }

        private static Expression BindCast(Type target, Expression operand, TraceValueExpressionLexer.Token open)
        {
            if (ImplicitConversion.IsNullLiteral(operand))
            {
                if (target.IsValueType && Nullable.GetUnderlyingType(target) == null)
                {
                    throw new TraceValueExpressionParseException($"Cannot convert null to '{target.Name}' because it is a non-nullable value type.", open.Position);
                }

                return Expression.Constant(null, target);
            }

            var source = operand.Type;
            if (source == target)
            {
                return operand;
            }

            if (IsReferenceOrUnboxingConversion(source, target))
            {
                return Expression.Convert(operand, target);
            }

            if (TraceValueExpressionOperators.IsNumericOrEnumConversion(source, target))
            {
                // Overflow is not checked (the C# default).
                return Expression.Convert(operand, target);
            }

            if (ImplicitConversion.HasConversionOperator(source, target, includeExplicit: true))
            {
                // A conversion operator defined by a type (the expression tree looks up the same one from the source or target type).
                return Expression.Convert(operand, target);
            }

            throw new TraceValueExpressionParseException($"Cannot convert type '{source.Name}' to '{target.Name}'.", open.Position);
        }

        // C# reference conversions (up, down, interface) and boxing / unboxing.
        private static bool IsReferenceOrUnboxingConversion(Type source, Type target)
        {
            if (target.IsAssignableFrom(source) || source.IsAssignableFrom(target))
            {
                return true;
            }

            // Between an interface and an unsealed class, the actual object may satisfy both.
            if (source.IsInterface)
            {
                return target.IsInterface || (!target.IsValueType && !target.IsSealed);
            }

            return target.IsInterface && !source.IsValueType && !source.IsSealed;
        }

        private static Expression BindNew(Type type, List<Expression> arguments, TraceValueExpressionLexer.Token newToken)
        {
            // As in C#, abstract types (including static classes) and interfaces cannot be created. The ctor of a delegate cannot be called from C# (it takes a function pointer).
            if (type.IsAbstract || type.IsInterface)
            {
                throw new TraceValueExpressionParseException($"Cannot create an instance of the abstract type or interface '{type.Name}'.", newToken.Position);
            }

            if (typeof(Delegate).IsAssignableFrom(type))
            {
                throw new TraceValueExpressionParseException($"Cannot create a delegate '{type.Name}' with 'new'.", newToken.Position);
            }

            if (arguments.Count == 0 && type.IsValueType)
            {
                return Expression.New(type);
            }

            // Non-public ctors can also be called (the same line as reading members).
            var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var constructor = ImplicitConversion.SelectBest(constructors, arguments, out var ambiguous);
            if (constructor == null)
            {
                throw new TraceValueExpressionParseException(
                    ambiguous
                        ? $"The call to a constructor of '{type.Name}' is ambiguous."
                        : $"No constructor of '{type.Name}' accepts {DescribeArguments(arguments)}.",
                    newToken.Position);
            }

            return Expression.New(constructor, ConvertArguments(constructor.GetParameters(), arguments));
        }

        /// <summary>Reads a list of arguments. The closing symbol is only checked, not read past (the caller binds and then advances).</summary>
        private List<Expression> ParseArguments(char close)
        {
            var arguments = new List<Expression>();
            if (Current.IsPunctuation(close))
            {
                throw new TraceValueExpressionParseException("Expected an argument.", Current.Position);
            }

            while (true)
            {
                arguments.Add(ParseExpression());
                if (Current.IsPunctuation(','))
                {
                    Advance();
                    continue;
                }

                if (!Current.IsPunctuation(close))
                {
                    throw ExpectedButFound(close);
                }

                return arguments;
            }
        }

        /// <summary>Looks up a variable in scope. null if it is not a variable (the caller reads it as a type name). A variable whose type could not be resolved is rejected with that reason.</summary>
        private Expression? FindVariable(TraceValueExpressionLexer.Token identifier)
        {
            for (var i = _lambdaParameters.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_lambdaParameters[i].Name, identifier.Text, StringComparison.Ordinal))
                {
                    return _lambdaParameters[i];
                }
            }

            for (var i = 0; i < _parameters.Count; i++)
            {
                if (string.Equals(_parameters[i].Name, identifier.Text, StringComparison.Ordinal))
                {
                    return _parameters[i];
                }
            }

            if (_unresolvedVariables.TryGetValue(identifier.Text, out var variableReason))
            {
                throw new TraceValueExpressionParseException(variableReason, identifier.Position, TraceValueExpressionCompilationStatus.TypeUnresolved);
            }

            return null;
        }

        /// <summary>If instance is null, a static field or property of type; otherwise a member of instance.</summary>
        private static Expression BindMember(Expression? instance, Type type, TraceValueExpressionLexer.Token name)
        {
            if (instance == null)
            {
                return BindStaticMember(type, name);
            }

            var member = InspectableMemberCatalog.Find(instance.Type, name.Text);
            if (member == null)
            {
                throw new TraceValueExpressionParseException(
                    TraceValueExpressionCalls.HasInstanceMethod(instance.Type, name.Text)
                        ? $"'{name.Text}' is a method. Call it with parentheses: {name.Text}(...)."
                        : $"No property or field '{name.Text}' exists in type '{instance.Type.Name}'.",
                    name.Position);
            }

            // Even for non-public members, Expression.Compile produces direct access that skips visibility checks (there is no reflection per evaluation).
            return member.Member is PropertyInfo property
                ? Expression.Property(instance, property)
                : Expression.Field(instance, (FieldInfo)member.Member);
        }

        private static Expression BindStaticMember(Type type, TraceValueExpressionLexer.Token name)
        {
            foreach (var member in type.GetMember(name.Text, MemberTypes.Field | MemberTypes.Property, StaticMembers))
            {
                if (member is FieldInfo field)
                {
                    // The values of const and enum members are in the metadata (there is no field to read).
                    return field.IsLiteral ? Expression.Constant(field.GetValue(null), field.FieldType) : Expression.Field(null, field);
                }

                if (member is PropertyInfo property && property.GetIndexParameters().Length == 0 && property.GetGetMethod(nonPublic: true) != null)
                {
                    return Expression.Property(null, property);
                }
            }

            throw new TraceValueExpressionParseException(
                TraceValueExpressionCalls.HasStaticMethod(type, name.Text)
                    ? $"'{name.Text}' is a method. Call it with parentheses: {name.Text}(...)."
                    : $"No static property, field or nested type '{name.Text}' exists in type '{type.Name}'.",
                name.Position);
        }

        private static Expression BindIndex(Expression instance, List<Expression> arguments, TraceValueExpressionLexer.Token open)
        {
            var type = instance.Type;
            if (type.IsArray)
            {
                var indexes = new Expression[arguments.Count];
                for (var i = 0; i < arguments.Count; i++)
                {
                    if (!ImplicitConversion.CanConvert(arguments[i], typeof(int)))
                    {
                        throw new TraceValueExpressionParseException($"Array index must be convertible to int (got {DescribeType(arguments[i])}).", open.Position);
                    }

                    indexes[i] = ImplicitConversion.Convert(arguments[i], typeof(int));
                }

                if (indexes.Length != type.GetArrayRank())
                {
                    throw new TraceValueExpressionParseException($"Wrong number of indices: the array has rank {type.GetArrayRank()}.", open.Position);
                }

                return indexes.Length == 1
                    ? Expression.ArrayIndex(instance, indexes[0])
                    : Expression.ArrayAccess(instance, indexes);
            }

            // As in C#, search from the most derived type and decide at the level where an applicable indexer is found.
            var anyIndexer = false;
            foreach (var declaring in InspectableMemberCatalog.SearchOrder(type))
            {
                var indexers = DeclaredIndexers(declaring);
                if (indexers.Count == 0)
                {
                    continue;
                }

                anyIndexer = true;
                var indexer = ImplicitConversion.SelectBest(indexers, arguments, out var ambiguous);
                if (ambiguous)
                {
                    throw new TraceValueExpressionParseException($"The indexer call on '{type.Name}' is ambiguous.", open.Position);
                }

                if (indexer != null)
                {
                    var getter = indexer.GetGetMethod()!;
                    return Expression.Call(instance, getter, ConvertArguments(indexer.GetIndexParameters(), arguments));
                }
            }

            throw new TraceValueExpressionParseException(
                anyIndexer
                    ? $"No indexer of '{type.Name}' accepts {DescribeArguments(arguments)}."
                    : $"Type '{type.Name}' has no indexer.",
                open.Position);
        }

        private static List<PropertyInfo> DeclaredIndexers(Type declaring)
        {
            var indexers = new List<PropertyInfo>();
            foreach (var property in declaring.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (property.GetIndexParameters().Length > 0 && property.GetGetMethod() != null)
                {
                    indexers.Add(property);
                }
            }

            return indexers;
        }

        private static Expression[] ConvertArguments(ParameterInfo[] parameters, List<Expression> arguments)
        {
            var converted = new Expression[arguments.Count];
            for (var i = 0; i < arguments.Count; i++)
            {
                converted[i] = ImplicitConversion.Convert(arguments[i], parameters[i].ParameterType);
            }

            return converted;
        }

        private static string DescribeArguments(List<Expression> arguments)
        {
            var types = new string[arguments.Count];
            for (var i = 0; i < arguments.Count; i++)
            {
                types[i] = DescribeType(arguments[i]);
            }

            return "(" + string.Join(", ", types) + ")";
        }

        private static string DescribeType(Expression argument) =>
            ImplicitConversion.IsNullLiteral(argument) ? "null" : argument.Type.Name;

        /// <summary>Checks that the current token is an identifier and returns it. Does not read on (the caller binds and then advances).</summary>
        private TraceValueExpressionLexer.Token RequireIdentifier(string what)
        {
            if (Current.Kind != TraceValueExpressionLexer.TokenKind.Identifier)
            {
                throw new TraceValueExpressionParseException($"Expected {what}.", Current.Position);
            }

            return Current;
        }

        private void Expect(char punctuation)
        {
            if (!Current.IsPunctuation(punctuation))
            {
                throw ExpectedButFound(punctuation);
            }

            Advance();
        }

        private TraceValueExpressionParseException ExpectedButFound(char punctuation)
        {
            var found = Current.Kind == TraceValueExpressionLexer.TokenKind.End ? "end of expression" : $"'{Current.Text}'";
            return new TraceValueExpressionParseException($"Expected '{punctuation}' but found {found}.", Current.Position);
        }
    }

    /// <summary>One segment of a type name (name and type arguments). Inside parentheses it is also read as a qualified name of a variable, so the name is held as a token.</summary>
    private sealed class TypeSegment
    {
        public TypeSegment(TraceValueExpressionLexer.Token name)
        {
            Name = name;
        }

        public TraceValueExpressionLexer.Token Name { get; }

        public List<TypeSyntax> Arguments { get; set; } = new List<TypeSyntax>();
    }

    /// <summary>Shape of a type name. The list of segments, and the array ranks in the order written from the left.</summary>
    private sealed class TypeSyntax
    {
        public TypeSyntax(List<TypeSegment> segments, List<int> ranks)
        {
            Segments = segments;
            Ranks = ranks;
        }

        public List<TypeSegment> Segments { get; }

        public List<int> Ranks { get; }

        public bool HasTypeArguments
        {
            get
            {
                foreach (var segment in Segments)
                {
                    if (segment.Arguments.Count > 0)
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }
}
