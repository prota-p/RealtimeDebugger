using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using System.Linq.Expressions;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions;

/// <summary>The parser of a subset of C#: the forms it accepts, the forms it rejects and their positions, and type resolution and overload selection.</summary>
public sealed class TraceValueExpressionParserTests
{
    private static readonly ClrTypeNameResolver TypeNames = new();

    private static readonly TraceValueExpressionCompiler Compiler = new(TypeNames);

    private static readonly Dictionary<string, string> NoUnresolvedVariables = new();

    private static ExpressionScopeVariable Var(string name, Type staticType) => ExpressionScopeVariable.Resolved(name, staticType);

    /// <summary>Compiles and evaluates in a scope of one variable. Fails if it is not accepted.</summary>
    private static object? Evaluate(string expression, string name, object value)
    {
        var result = Compiler.Compile(3, expression, [Var(name, value.GetType())]);
        Assert.True(result.IsAccepted, $"{result.Status}: {result.ErrorSummary}");
        var evaluation = result.Compiled!.Evaluate([value]);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        return evaluation.Value;
    }

    private static TraceValueExpressionParseException ParseFails(string expression, params (string Name, Type Type)[] variables)
    {
        var parameters = new List<ParameterExpression>();
        foreach (var (name, type) in variables)
        {
            parameters.Add(Expression.Parameter(type, name));
        }

        return Assert.Throws<TraceValueExpressionParseException>(
            () => TraceValueExpressionParser.Parse(expression, parameters, NoUnresolvedVariables, TypeNames));
    }

    private static ConstantExpression ParseLiteral(string literal) =>
        Assert.IsAssignableFrom<ConstantExpression>(TraceValueExpressionParser.Parse(literal, [], NoUnresolvedVariables, TypeNames).Body);

    // ==== Literals ====

    [Theory]
    [InlineData("42", typeof(int), 42)]
    [InlineData("2147483648", typeof(uint), 2147483648u)]
    [InlineData("4294967296", typeof(long), 4294967296L)]
    [InlineData("42u", typeof(uint), 42u)]
    [InlineData("42L", typeof(long), 42L)]
    [InlineData("42UL", typeof(ulong), 42UL)]
    [InlineData("0xFF", typeof(int), 255)]
    [InlineData("0b1010", typeof(int), 10)]
    [InlineData("1_000", typeof(int), 1000)]
    [InlineData("1.5", typeof(double), 1.5)]
    [InlineData("1e3", typeof(double), 1000.0)]
    [InlineData("1.5f", typeof(float), 1.5f)]
    [InlineData("2d", typeof(double), 2.0)]
    [InlineData("true", typeof(bool), true)]
    [InlineData("'a'", typeof(char), 'a')]
    public void Parse_ShouldTypeLiterals_AsCSharpDoes(string literal, Type expectedType, object expectedValue)
    {
        var constant = ParseLiteral(literal);

        Assert.Equal(expectedType, constant.Type);
        Assert.Equal(expectedValue, constant.Value);
    }

    [Fact]
    public void Parse_ShouldReadDecimalAndStringEscapes()
    {
        Assert.Equal(1.25m, ParseLiteral("1.25m").Value);
        Assert.Equal("a\"b\\c\né\t", ParseLiteral("\"a\\\"b\\\\c\\n\\u00e9\\t\"").Value);
        Assert.Equal('\'', ParseLiteral("'\\''").Value);
    }

    [Fact]
    public void Parse_ShouldTypeNullLiteral_AsUntypedNull()
    {
        var constant = ParseLiteral("null");

        Assert.Null(constant.Value);
        Assert.Equal(typeof(object), constant.Type);
    }

    // ==== The same meaning as C# (no syntax of its own) ====

    [Fact]
    public void Compile_ShouldRequireNew_ForConstructors()
    {
        Assert.Equal("occupied", Evaluate($"board.Cells[new {Here}.GridKey(1, 2)]", "board", CreateBoard()));

        // A type name without new is not a value (only static members can be written after a type).
        var withoutNew = Compiler.Compile(3, $"board.Cells[{Here}.GridKey(1, 2)]", [Var("board", typeof(Board))]);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, withoutNew.Status);
        Assert.Contains("'GridKey' is a type, not a value. Use 'new'", withoutNew.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldConstructStructWithoutArguments()
    {
        var board = CreateBoard();
        board.Cells[default] = "origin";

        Assert.Equal("origin", Evaluate($"board.Cells[new {Here}.GridKey()]", "board", board));
    }

    [Fact]
    public void Compile_ShouldNew_GenericAndKeywordTypes_WrittenAsInCSharp()
    {
        Assert.Equal("a", Evaluate("new System.Collections.Generic.KeyValuePair<int, string>(1, \"a\").Value", "board", CreateBoard()));
        Assert.Equal("aaa", Evaluate("new string('a', 3)", "board", CreateBoard()));
        Assert.Equal(0, Evaluate("new int()", "board", CreateBoard()));
        Assert.Equal("Int32", Evaluate($"new {Here}.Outer<int>.Inner().Label", "board", CreateBoard()));
    }

    [Theory]
    [InlineData("new (\"System.Text.StringBuilder, System.Runtime\")()", "Expected type name after 'new'")]
    [InlineData("new int[](1)", "Array creation is not supported")]
    [InlineData("new " + Here + ".IWeapon()", "abstract type or interface 'IWeapon'")]
    [InlineData("new System.IO.Stream()", "abstract type or interface 'Stream'")]
    [InlineData("new System.Action(board)", "Cannot create a delegate 'Action'")]
    public void Compile_ShouldRejectNew_ThatCSharpWouldNotCompile(string expression, string reason)
    {
        var result = Compiler.Compile(3, expression, [Var("board", typeof(Board))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        Assert.Contains(reason, result.ErrorSummary);
    }

    [Theory]
    [InlineData("new GridKey(1, 2)", "namespace-qualified")]
    [InlineData("new No.Such.Type(1)", "was not found")]
    public void Compile_ShouldReportTypeUnresolved_ForUnknownNewTypes(string expression, string reason)
    {
        var result = Compiler.Compile(3, expression, [Var("board", typeof(Board))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, result.Status);
        Assert.Contains(reason, result.ErrorSummary);
    }

    [Fact]
    public void Parse_ShouldRejectNew_OfTypeDefinedInMoreThanOneAssembly_WithoutSuggestingTheStringForm()
    {
        // new does not accept a CLR type name as a string, so the guidance for casts (write it as a string) is not shown.
        var failure = Assert.Throws<TraceValueExpressionParseException>(
            () => TraceValueExpressionParser.Parse("new Shop.Money(1)", [], NoUnresolvedVariables, new AmbiguousTypeNames()));
        var castFailure = Assert.Throws<TraceValueExpressionParseException>(
            () => TraceValueExpressionParser.Parse("(Shop.Money)x", [Expression.Parameter(typeof(object), "x")], NoUnresolvedVariables, new AmbiguousTypeNames()));

        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, failure.Status);
        Assert.Contains("cannot be created with 'new'", failure.Message);
        Assert.DoesNotContain("string literal", failure.Message);
        Assert.Contains("string literal", castFailure.Message);
    }

    /// <summary>A resolver that answers "it is in two or more assemblies" for every qualified name.</summary>
    private sealed class AmbiguousTypeNames : IClrTypeNameResolver
    {
        public Type? Resolve(string clrTypeName) => null;

        public Type? ResolveQualified(IReadOnlyList<string> names, IReadOnlyList<int> arities, out bool ambiguous)
        {
            ambiguous = true;
            return null;
        }
    }

    [Fact]
    public void Compile_ShouldBeCaseSensitive()
    {
        var result = Compiler.Compile(3, "board.name", [Var("board", typeof(Board))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        Assert.Contains("'name'", result.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldNotTreatMemberAccessAsDictionaryKey()
    {
        var result = Compiler.Compile(3, "labels.alpha", [Var("labels", typeof(Dictionary<string, int>))]);

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
    }

    [Fact]
    public void Compile_ShouldAcceptParenthesesAndVerbatimIdentifiers()
    {
        Assert.Equal("board", Evaluate("(board).Name", "board", CreateBoard()));
        Assert.Equal("board", Evaluate("@class.Name", "class", CreateBoard()));
    }

    // ==== Rejection and position ====

    [Theory]
    [InlineData("board..Name", 7, "Expected member name")]
    [InlineData("board.Name ^ 1", 12, "Bitwise operator '^' is not supported")]
    [InlineData("board.Name.Trim", 12, "'Trim' is a method. Call it with parentheses")]
    [InlineData("board.Cells[", 13, "Unexpected end of expression")]
    [InlineData("board.Cells[1", 14, "Expected ']'")]
    [InlineData("board.Name board", 12, "Unexpected 'board'")]
    [InlineData("\"open", 1, "Unterminated string literal")]
    [InlineData("board[1]", 6, "has no indexer")]
    public void Parse_ShouldReportPositionAndReason(string expression, int column, string reason)
    {
        var failure = ParseFails(expression, ("board", typeof(Board)));

        Assert.Equal(column, failure.Position + 1);
        Assert.Contains(reason, failure.Message);
        Assert.Contains($"column {column}", failure.Message);
    }

    [Theory]
    [InlineData("missing + 1", nameof(TraceValueExpressionCompilationStatus.UnknownVariable), 1)]
    [InlineData("board + missing", nameof(TraceValueExpressionCompilationStatus.UnknownVariable), 9)]
    [InlineData("board.Cells[new No.Such.Ghost(1)] +", nameof(TraceValueExpressionCompilationStatus.TypeUnresolved), 17)]
    public void Compile_ShouldReportFirstFailureInReadingOrder(string expression, string expected, int column)
    {
        // Tokens are also read only as needed, so an earlier binding failure is reported before a token error that comes later.
        var result = Compiler.Compile(3, expression, [Var("board", typeof(Board))]);

        Assert.Equal(expected, result.Status.ToString());
        Assert.Contains($"column {column}", result.ErrorSummary);
    }

    // ==== Indexers, arrays, inherited interfaces ====

    [Fact]
    public void Compile_ShouldPickMostSpecificIndexerOverload()
    {
        var indexed = new Overloaded();

        Assert.Equal("int", Evaluate("x[1]", "x", indexed));
        Assert.Equal("long", Evaluate("x[1L]", "x", indexed));
        Assert.Equal("string", Evaluate("x[\"k\"]", "x", indexed));
        Assert.Equal("long", Evaluate("x[4294967296]", "x", indexed));
    }

    [Fact]
    public void Compile_ShouldNarrowIntConstant_OnlyWhenItFits()
    {
        Assert.Equal((byte)7, Evaluate("x[7]", "x", new ByteIndexed()));

        var tooLarge = Compiler.Compile(3, "x[300]", [Var("x", typeof(ByteIndexed))]);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, tooLarge.Status);
        Assert.Contains("(Int32)", tooLarge.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldRejectAmbiguousNullArgument()
    {
        Assert.Equal("string", Evaluate("x[null]", "x", new Overloaded()));

        var ambiguous = Compiler.Compile(3, "x[null]", [Var("x", typeof(AmbiguousForNull))]);
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, ambiguous.Status);
        Assert.Contains("ambiguous", ambiguous.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldIndexArraysOfAnyRank()
    {
        Assert.Equal(20, Evaluate("values[1]", "values", new[] { 10, 20, 30 }));
        Assert.Equal(3, Evaluate("values.Length", "values", new[] { 10, 20, 30 }));
        Assert.Equal("b", Evaluate("grid[0, 1]", "grid", new[,] { { "a", "b" }, { "c", "d" } }));
    }

    [Fact]
    public void Compile_ShouldIndexStrings()
    {
        Assert.Equal('b', Evaluate("text[1]", "text", "abc"));
    }

    [Fact]
    public void Compile_ShouldFindMembersInheritedFromInterfaces()
    {
        // Count of IReadOnlyList<T> is declared by IReadOnlyCollection<T>. It must be reachable even when the static type of the variable is an interface.
        var result = Compiler.Compile(3, "items.Count", [Var("items", typeof(IReadOnlyList<int>))]);
        Assert.True(result.IsAccepted, result.ErrorSummary);
        Assert.Equal(2, result.Compiled!.Evaluate([new List<int> { 5, 6 }]).Value);

        var indexed = Compiler.Compile(3, "items[1]", [Var("items", typeof(IReadOnlyList<int>))]);
        Assert.Equal(6, indexed.Compiled!.Evaluate([new List<int> { 5, 6 }]).Value);
    }

    [Fact]
    public void Compile_ShouldPreferMostDerivedMember_WhenHidden()
    {
        Assert.Equal("derived", Evaluate("x.Label", "x", new HidingDerived()));
    }

    // ==== Casts ====

    // The mock types are nested, so their C# type names are written from the outer type.
    private const string Here = "RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions.TraceValueExpressionParserTests";

    private static object? EvaluateAs(string expression, Type staticType, object value)
    {
        var result = Compiler.Compile(3, expression, [Var("x", staticType)]);
        Assert.True(result.IsAccepted, $"{result.Status}: {result.ErrorSummary}");
        var evaluation = result.Compiled!.Evaluate([value]);
        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        return evaluation.Value;
    }

    private static TraceValueExpressionCompilationResult CompileAs(string expression, Type staticType) =>
        Compiler.Compile(3, expression, [Var("x", staticType)]);

    [Fact]
    public void Compile_ShouldCastToDerivedType_FromBaseOrInterface()
    {
        Assert.Equal(1.5f, EvaluateAs($"(({Here}.Laser)x).Heat", typeof(Weapon), new Laser()));
        Assert.Equal(1.5f, EvaluateAs($"(({Here}.Laser)x).Heat", typeof(IWeapon), new Laser()));
        Assert.Equal(7, EvaluateAs($"(({Here}.Weapon)x).Damage", typeof(object), new Laser()));
    }

    [Fact]
    public void Compile_ShouldCastTheWholePostfixChain_AsCSharpDoes()
    {
        // (T)x.y is (T)(x.y).
        Assert.Equal(80, EvaluateAs($"(({Here}.Cooler)x.Part).Temperature", typeof(Weapon), new Laser()));
    }

    [Fact]
    public void Compile_ShouldAcceptKeywordsGenericsNestedTypesAndArrays()
    {
        Assert.Equal(2, EvaluateAs("((System.Collections.Generic.List<int>)x).Count", typeof(object), new List<int> { 1, 2 }));
        Assert.Equal(1, EvaluateAs("((System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int>>)x).Count", typeof(object), new Dictionary<string, List<int>> { ["a"] = [] }));
        Assert.Equal("Int32", EvaluateAs($"(({Here}.Outer<int>.Inner)x).Label", typeof(object), new Outer<int>.Inner()));
        Assert.Equal("b", EvaluateAs("((string[,])x)[0, 1]", typeof(object), new[,] { { "a", "b" } }));
        Assert.Equal(2, EvaluateAs("((int[][,])x)[0][0, 1]", typeof(object), new int[][,] { new[,] { { 1, 2 } } }));
    }

    [Fact]
    public void Compile_ShouldUnboxValueTypes()
    {
        Assert.Equal(3, EvaluateAs($"(({Here}.GridKey)x).Y", typeof(object), new GridKey(2, 3)));
        Assert.Equal(5, EvaluateAs("(int)x", typeof(object), 5));
    }

    [Fact]
    public void Compile_ShouldCastByClrTypeName_ForTypesCSharpCannotName()
    {
        // An anonymous type cannot be written with a C# type name. Its CLR type name (with the assembly name) is written as a string literal.
        var anonymous = new { Score = 5 };

        Assert.Equal(5, EvaluateAs($"((\"{anonymous.GetType().AssemblyQualifiedName}\")x).Score", typeof(object), anonymous));
    }

    [Fact]
    public void Compile_ShouldKeepParenthesesThatAreNotCasts()
    {
        Assert.Equal("board", Evaluate("(board.Name)", "board", CreateBoard()));
        Assert.Equal(5, Evaluate("(\"board\").Length", "board", CreateBoard()));
        Assert.Equal("occupied", Evaluate($"(board.Cells)[new {Here}.GridKey(1, 2)]", "board", CreateBoard()));
        Assert.Equal('r', Evaluate("(board.Name[3])", "board", CreateBoard()));
    }

    [Fact]
    public void Compile_ShouldFailAtRuntime_WhenTheObjectIsNotOfTheCastType()
    {
        // As in C#, the evaluation fails if the actual object is of another type (unevaluable only for that time).
        var result = CompileAs($"(({Here}.Laser)x).Heat", typeof(Weapon));

        Assert.True(result.IsAccepted, result.ErrorSummary);
        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, result.Compiled!.Evaluate([new Weapon()]).Status);
    }

    [Theory]
    [InlineData("(bool)x", "Cannot convert type")]
    [InlineData("(string)x", "Cannot convert type 'Int32' to 'String'")]
    [InlineData("(System.Collections.Generic.List<int>).Count", "Expected an expression after the cast")]
    public void Compile_ShouldRejectCastsCSharpWouldNotCompileOrThatAreNotReferenceConversions(string expression, string reason)
    {
        var result = CompileAs(expression, typeof(int));

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        Assert.Contains(reason, result.ErrorSummary);
    }

    [Theory]
    [InlineData("(Laser)x", "namespace-qualified")]
    [InlineData("(No.Such.Type)x", "was not found")]
    [InlineData("((\"No.Such.Type, NoSuchAssembly\")x).Heat", "could not be resolved")]
    public void Compile_ShouldReportTypeUnresolved_ForUnknownCastTypes(string expression, string reason)
    {
        var result = CompileAs(expression, typeof(Weapon));

        Assert.Equal(TraceValueExpressionCompilationStatus.TypeUnresolved, result.Status);
        Assert.Contains(reason, result.ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldReportBindingFailureInParentheses_BeforeLaterTokens()
    {
        // Binding of a qualified name in parentheses is delayed until it is known to be a type or a variable, but a binding failure earlier in reading order is returned before a later token error.
        var result = CompileAs("(missing.Name) + 1", typeof(Weapon));

        Assert.Equal(TraceValueExpressionCompilationStatus.UnknownVariable, result.Status);
        Assert.Contains("column 2", result.ErrorSummary);
    }

    // ==== Mock types of the observed code ====

    private interface IWeapon
    {
        int Damage { get; }
    }

    private class Weapon : IWeapon
    {
        public int Damage => 7;

        public object Part { get; } = new Cooler();
    }

    private sealed class Laser : Weapon
    {
        public float Heat => 1.5f;
    }

    private sealed class Cooler
    {
        public int Temperature => 80;
    }

    private sealed class Outer<T>
    {
        public sealed class Inner
        {
            public string Label => typeof(T).Name;
        }
    }

    private static Board CreateBoard() => new() { Name = "board", Cells = new Dictionary<GridKey, string> { [new GridKey(1, 2)] = "occupied" } };

    private sealed class Board
    {
        public required string Name { get; init; }

        public required Dictionary<GridKey, string> Cells { get; init; }
    }

    private readonly record struct GridKey(int X, int Y);

    private sealed class PrivateOnly
    {
        private PrivateOnly()
        {
        }
    }

    private sealed class Overloaded
    {
        public string this[int index] => "int";

        public string this[long index] => "long";

        public string this[string key] => "string";
    }

    private sealed class ByteIndexed
    {
        public byte this[byte index] => index;
    }

    private sealed class AmbiguousForNull
    {
        public string this[string key] => "string";

        public string this[Uri key] => "uri";
    }

    private class HidingBase
    {
        public string Label => "base";
    }

    private sealed class HidingDerived : HidingBase
    {
        public new string Label => "derived";
    }
}
