using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions;

/// <summary>Operators in expressions: they have the same precedence, type rules, and result types as C#, and combinations that are errors in C# are rejected.</summary>
public sealed class TraceValueExpressionOperatorTests
{
    private const string Here = "RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions.TraceValueExpressionOperatorTests";

    private static readonly TraceValueExpressionCompiler Compiler = new(new ClrTypeNameResolver());

    private static (string Name, Type Type, object? Value) V<T>(string name, T value) => (name, typeof(T), value);

    private static TraceValueEvaluation Run(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, variables);
        Assert.True(result.IsAccepted, $"{expression} → {result.Status}: {result.ErrorSummary}");
        return result.Compiled!.Evaluate(variables.Select(v => v.Value).ToArray());
    }

    private static TraceValueExpressionCompilationResult Compile(string expression, params (string Name, Type Type, object? Value)[] variables) =>
        Compiler.Compile(3, expression, variables.Select(v => ExpressionScopeVariable.Resolved(v.Name, v.Type)).ToArray());

    /// <summary>Evaluates and returns the value. That the result type is also the same as in C# is confirmed by the type of the expected value.</summary>
    private static object? Eval(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var evaluation = Run(expression, variables);
        Assert.True(evaluation.Status == TraceValueEvaluationStatus.Ok, $"{expression} → {evaluation.Status}: {evaluation.Detail}");
        return evaluation.Value;
    }

    private static string Rejected(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, variables);
        Assert.False(result.IsAccepted, $"{expression} should be rejected");
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        return result.ErrorSummary;
    }

    // ==== Precedence and associativity ====

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("10 - 4 - 3", 3)]
    [InlineData("7 / 2", 3)]
    [InlineData("7 % 4", 3)]
    [InlineData("-a + 1", -1)]
    [InlineData("a - -a", 4)]
    [InlineData("+a", 2)]
    public void Arithmetic_ShouldFollowCSharpPrecedence(string expression, int expected)
    {
        Assert.Equal(expected, Eval(expression, V("a", 2)));
    }

    [Theory]
    [InlineData("1 + 2 * 3 == 7 && true || false", true)]
    [InlineData("false || true && false", false)]
    [InlineData("true || false && false", true)]
    [InlineData("1 < 2 == true", true)]
    [InlineData("!false && 2 >= 2", true)]
    [InlineData("1 + 1 > 1 ? true : false", true)]
    public void Operators_ShouldBindAsInCSharp(string expression, bool expected)
    {
        Assert.Equal(expected, Eval(expression));
    }

    [Fact]
    public void ConditionalAndCoalesce_ShouldAssociateToTheRight()
    {
        Assert.Equal(3, Eval("flag ? 1 : flag ? 2 : 3", V("flag", false)));
        Assert.Equal("c", Eval("a ?? b ?? \"c\"", V<string?>("a", null), V<string?>("b", null)));
        Assert.Equal("x1", Eval("a ?? \"x\" + 1", V<string?>("a", null)));
    }

    // ==== Numeric promotion ====

    [Fact]
    public void Arithmetic_ShouldPromoteNumbers_AsCSharpDoes()
    {
        Assert.Equal(3, Eval("a + b", V("a", (byte)1), V("b", (byte)2)));
        Assert.Equal(3L, Eval("a + b", V("a", 1), V("b", 2L)));
        Assert.Equal(3.5, Eval("a + b", V("a", 1), V("b", 2.5)));
        Assert.Equal(3.5, Eval("a + b", V("a", 1f), V("b", 2.5)));
        Assert.Equal(3L, Eval("a + b", V("a", 1u), V("b", 2)));
        Assert.Equal(3u, Eval("a + 2", V("a", 1u)));
        Assert.Equal(3.5m, Eval("a + b", V("a", 1), V("b", 2.5m)));
        Assert.Equal(98, Eval("c + 1", V("c", 'a')));
        Assert.Equal(-1L, Eval("-a", V("a", 1u)));
        Assert.Equal(int.MinValue, Eval("a + 1", V("a", int.MaxValue)));
    }

    [Fact]
    public void Comparison_ShouldAdaptIntConstants_ToUnsignedOperands()
    {
        Assert.Equal(true, Eval("a > 0", V("a", 5UL)));
        Assert.Equal(true, Eval("a == 5", V("a", (byte)5)));
        Assert.Equal(true, Eval("a == 5", V("a", (short)5)));
        Assert.Equal(true, Eval("c == 'a'", V("c", 'a')));
    }

    [Theory]
    [InlineData("a + b", "Operator '+' cannot be applied to operands of type 'UInt64' and 'Int32'")]
    [InlineData("a > -1", "Operator '>' cannot be applied")]
    [InlineData("-a", "Operator '-' cannot be applied to an operand of type 'UInt64'")]
    public void Arithmetic_ShouldRejectUlongWithSigned(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("a", 5UL), V("b", 1)));
    }

    [Fact]
    public void Arithmetic_ShouldRejectDecimalWithFloatingPoint()
    {
        Assert.Contains("'Decimal' and 'Double'", Rejected("a + b", V("a", 1m), V("b", 2.5)));
    }

    [Fact]
    public void Division_ShouldFailThatEvaluationOnly_WhenDividingByZero()
    {
        var evaluation = Run("a / b", V("a", 1), V("b", 0));

        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, evaluation.Status);
        Assert.Contains("DivideByZeroException", evaluation.Detail);
    }

    // ==== Strings ====

    [Fact]
    public void Plus_ShouldConcatenate_WhenEitherOperandIsString()
    {
        Assert.Equal("board1", Eval("name + 1", V("name", "board")));
        Assert.Equal("1board", Eval("1 + name", V("name", "board")));
        Assert.Equal("board", Eval("name + null", V("name", "board")));
        Assert.Equal("xboard!", Eval("'x' + name + \"!\"", V("name", "board")));
        Assert.Equal("3board", Eval("1 + 2 + name", V("name", "board")));
    }

    [Fact]
    public void Equality_ShouldCompareStringsByContent()
    {
        var other = new string("board".ToCharArray());

        Assert.Equal(true, Eval("a == b", V("a", "board"), V("b", other)));
        Assert.Equal(false, Eval("a != b", V("a", "board"), V("b", other)));
        Assert.Equal(true, Eval("a == \"board\"", V("a", other)));
        Assert.Equal(true, Eval("a != null", V("a", other)));
        Assert.Contains("Operator '<'", Rejected("a < b", V("a", "x"), V("b", "y")));
    }

    // ==== Equality ====

    [Fact]
    public void Equality_ShouldCompareReferences_ForTypesWithoutOperator()
    {
        var plain = new Plain();

        Assert.Equal(true, Eval("a == b", V("a", plain), V("b", plain)));
        Assert.Equal(false, Eval("a == b", V("a", plain), V("b", new Plain())));
        Assert.Equal(true, Eval("a == b", V<object>("a", plain), V("b", plain)));
        Assert.Equal(true, Eval("a == null", V<Plain?>("a", null)));
        Assert.Equal(true, Eval("null != a", V("a", plain)));
    }

    [Fact]
    public void Equality_ShouldCallTheOperatorTheTypeDefines()
    {
        // A record is compared by its content. Unity's Object answers that a destroyed one is equal to null.
        Assert.Equal(true, Eval("a == b", V("a", new Money(5)), V("b", new Money(5))));
        Assert.Equal(true, Eval("a != b", V("a", new Money(5)), V("b", new Money(6))));
        Assert.Equal(true, Eval("a == null", V("a", new FakeUnityObject { Destroyed = true })));
        Assert.Equal(false, Eval("a is null", V("a", new FakeUnityObject { Destroyed = true })));
    }

    [Theory]
    [InlineData("a == b", "Operator '==' cannot be applied to operands of type 'Bare' and 'Bare'")]
    [InlineData("a == null", "Operator '==' cannot be applied to operands of type 'Bare' and '<null>'")]
    [InlineData("a == 1", "'Bare' and 'Int32'")]
    public void Equality_ShouldRejectStructsWithoutOperator(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("a", new Bare()), V("b", new Bare())));
    }

    [Fact]
    public void Equality_ShouldRejectUnrelatedTypes()
    {
        Assert.Contains("'Plain' and 'String'", Rejected("a == b", V("a", new Plain()), V("b", "x")));
        Assert.Contains("'Int32' and 'String'", Rejected("a == b", V("a", 1), V("b", "x")));
        Assert.Contains("'Object' and 'Int32'", Rejected("a == 1", V<object>("a", 1)));
    }

    [Fact]
    public void Enums_ShouldCompareWithTheSameEnum_AndWithZero()
    {
        Assert.Equal(true, Eval($"k == ({Here}.Kind)2", V("k", Kind.Laser)));
        Assert.Equal(true, Eval("k == other", V("k", Kind.Laser), V("other", Kind.Laser)));
        Assert.Equal(true, Eval("k != 0", V("k", Kind.Laser)));
        Assert.Equal(true, Eval("k > other", V("k", Kind.Laser), V("other", Kind.Cannon)));
        Assert.Contains("'Kind' and 'Int32'", Rejected("k == 2", V("k", Kind.Laser)));
        Assert.Contains("'Kind' and 'Int32'", Rejected("k < 0", V("k", Kind.Laser)));
    }

    // ==== Operators a type defines ====

    [Fact]
    public void Operators_ShouldUseTheOnesTheTypeDefines()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var end = start.AddMinutes(90);

        Assert.Equal(TimeSpan.FromMinutes(90), Eval("b - a", V("a", start), V("b", end)));
        Assert.Equal(true, Eval("a < b", V("a", start), V("b", end)));
        Assert.Equal(TimeSpan.FromMinutes(3), Eval("t + t + t", V("t", TimeSpan.FromMinutes(1))));
        Assert.Equal(TimeSpan.FromMinutes(-1), Eval("-t", V("t", TimeSpan.FromMinutes(1))));
        Assert.Equal(true, Eval("a > 1", V("a", 1.5m)));
        Assert.Equal(new Money(8), Eval("a + b", V("a", new Money(5)), V("b", new Money(3))));
    }

    // ==== Lifting of T? ====

    [Fact]
    public void Nullable_ShouldLift_AsCSharpDoes()
    {
        Assert.Null(Eval("a + 1", V<int?>("a", null)));
        Assert.Equal(6, Eval("a + 1", V<int?>("a", 5)));
        Assert.Equal(6L, Eval("a + b", V<int?>("a", 5), V("b", 1L)));
        Assert.Equal(true, Eval("a == null", V<int?>("a", null)));
        Assert.Equal(true, Eval("a != null", V<int?>("a", 5)));
        Assert.Equal(true, Eval("a == 5", V<int?>("a", 5)));
        Assert.Equal(false, Eval("a == 5", V<int?>("a", null)));
        Assert.Equal(false, Eval("a < 5", V<int?>("a", null)));
        Assert.Equal(false, Eval("a >= 5", V<int?>("a", null)));
        Assert.Equal(true, Eval("a == b", V<int?>("a", null), V<int?>("b", null)));
        Assert.Equal(true, Eval("f == true", V<bool?>("f", true)));
        Assert.Equal(true, Eval("k == null", V<Kind?>("k", null)));
        Assert.Null(Eval("-a", V<int?>("a", null)));
    }

    [Fact]
    public void Nullable_ShouldLiftOperatorsTheTypeDefines()
    {
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.Null(Eval("b - a", V<DateTime?>("a", null), V<DateTime?>("b", start)));
        Assert.Equal(TimeSpan.FromHours(1), Eval("b - a", V<DateTime?>("a", start), V<DateTime?>("b", start.AddHours(1))));
        Assert.Equal(false, Eval("a < b", V<DateTime?>("a", null), V("b", start)));
        Assert.Equal(true, Eval("a == b", V<DateTime?>("a", start), V("b", start)));
    }

    // ==== Logical ====

    [Fact]
    public void Logical_ShouldShortCircuit()
    {
        // The right side is not evaluated, so the intermediate null is not hit.
        Assert.Equal(false, Eval("x != null && x.Size > 1", V<Plain?>("x", null)));
        Assert.Equal(true, Eval("x == null || x.Size > 1", V<Plain?>("x", null)));
        Assert.Equal(true, Eval("x != null && x.Size > 1", V("x", new Plain { Size = 2 })));
        Assert.Equal(TraceValueEvaluationStatus.IntermediateNull, Run("x.Size > 1", V<Plain?>("x", null)).Status);
    }

    [Theory]
    [InlineData("1 && 2", "Operator '&&' cannot be applied to operands of type 'Int32' and 'Int32'")]
    [InlineData("!1", "Operator '!' cannot be applied to an operand of type 'Int32'")]
    [InlineData("f && true", "'Boolean?' and 'Boolean'")]
    public void Logical_ShouldAcceptOnlyBool(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V<bool?>("f", true)));
    }

    // ==== Conditional and ?? ====

    [Fact]
    public void Conditional_ShouldTypeBranches_AsCSharpDoes()
    {
        Assert.Equal(1, Eval("flag ? 1 : 2", V("flag", true)));
        Assert.Equal(2.5, Eval("flag ? 1 : 2.5", V("flag", false)));
        Assert.Equal(1.0, Eval("flag ? 1 : 2.5", V("flag", true)));
        Assert.Null(Eval("flag ? name : null", V("flag", false), V("name", "x")));
        Assert.Null(Eval("flag ? null : n", V("flag", true), V<int?>("n", 3)));
        Assert.Equal(3, Eval("flag ? n : 3", V("flag", false), V<int?>("n", null)));
    }

    [Theory]
    [InlineData("flag ? 1 : null", "no common type")]
    [InlineData("flag ? name : 1", "no common type ('String' and 'Int32')")]
    [InlineData("1 ? 2 : 3", "The condition of '?:' must be bool")]
    [InlineData("flag ? 1", "Expected ':'")]
    public void Conditional_ShouldRejectWhatCSharpRejects(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("flag", true), V("name", "x")));
    }

    [Fact]
    public void Coalesce_ShouldUnwrapNullable_WhenTheRightIsTheValueType()
    {
        Assert.Equal("(none)", Eval("name ?? \"(none)\"", V<string?>("name", null)));
        Assert.Equal("x", Eval("name ?? \"(none)\"", V<string?>("name", "x")));
        Assert.Equal(0, Eval("n ?? 0", V<int?>("n", null)));
        Assert.Equal(7, Eval("n ?? 0", V<int?>("n", 7)));
        Assert.Equal(7, Eval("n ?? m ?? 0", V<int?>("n", null), V<int?>("m", 7)));
        Assert.Contains("Operator '??'", Rejected("i ?? 0", V("i", 1)));
        Assert.Contains("Operator '??'", Rejected("name ?? 0", V("name", "x")));
    }

    // ==== Null-conditional ====

    [Fact]
    public void NullConditional_ShouldSkipTheRestOfTheChain_WhenTheLeftIsNull()
    {
        var parent = new Plain { Size = 3, Child = new Plain { Size = 4, Name = "child" }, Items = [10, 20] };

        Assert.Null(Eval("x?.Name", V<Plain?>("x", null)));
        Assert.Null(Eval("x?.Child.Name.Length", V<Plain?>("x", null)));
        Assert.Equal(5, Eval("x?.Child.Name.Length", V("x", parent)));
        Assert.Null(Eval("x.Child?.Child?.Name", V("x", parent)));
        Assert.Equal(20, Eval("x?.Items[1]", V("x", parent)));
        Assert.Equal(20, Eval("x.Items?[1]", V("x", parent)));
        Assert.Null(Eval("x.Child.Items?[1]", V("x", parent)));
        Assert.Equal("(none)", Eval("x.Child?.Child?.Name ?? \"(none)\"", V("x", parent)));
        Assert.Equal(true, Eval("x?.Size > 2", V("x", parent)));
        Assert.Equal(false, Eval("x?.Size > 2", V<Plain?>("x", null)));
        Assert.Equal(2, Eval("n?.Days", V<TimeSpan?>("n", TimeSpan.FromDays(2))));
        Assert.Null(Eval("n?.Days", V<TimeSpan?>("n", null)));
    }

    [Fact]
    public void NullConditional_ShouldEvaluateTheLeftOnce()
    {
        var counting = new CountingParent();

        Assert.Equal("child", Eval("x.Child?.Name", V("x", counting)));
        Assert.Equal(1, counting.Reads);
    }

    [Fact]
    public void NullConditional_ShouldRejectOperandsThatAreNeverNull()
    {
        Assert.Contains("Operator '?' cannot be applied to an operand of type 'Int32'", Rejected("i?.ToString", V("i", 1)));
    }

    // ==== is ====

    [Fact]
    public void Is_ShouldTestTheRuntimeType_AndNull()
    {
        Assert.Equal(true, Eval($"x is {Here}.Derived", V<Plain>("x", new Derived())));
        Assert.Equal(false, Eval($"x is {Here}.Derived", V("x", new Plain())));
        Assert.Equal(true, Eval($"x is not {Here}.Derived", V("x", new Plain())));
        Assert.Equal(true, Eval("x is string", V<object>("x", "s")));
        Assert.Equal(true, Eval("x is System.Collections.Generic.List<int>", V<object>("x", new List<int>())));
        Assert.Equal(true, Eval("x is null", V<Plain?>("x", null)));
        Assert.Equal(true, Eval("x is not null", V("x", new Plain())));
        Assert.Equal(true, Eval("n is null", V<int?>("n", null)));
        Assert.Equal(5, Eval($"x is {Here}.Derived ? (({Here}.Derived)x).Extra : 0", V<Plain>("x", new Derived())));
    }

    [Theory]
    [InlineData("i is null", "A value of type 'Int32' is never null")]
    [InlineData("i is { }", "Braces are not supported")]
    [InlineData("i is > 0", "Other patterns are not supported")]
    public void Is_ShouldRejectOtherPatterns(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("i", 1)));
    }

    // ==== Casts ====

    [Fact]
    public void Cast_ShouldConvertNumbersAndEnums()
    {
        Assert.Equal(3.5, Eval("(double)a / b", V("a", 7), V("b", 2)));
        Assert.Equal(7L, Eval("(long)a", V("a", 7)));
        Assert.Equal(3, Eval("(int)d", V("d", 3.9)));
        Assert.Equal((byte)1, Eval("(byte)a", V("a", 257)));
        Assert.Equal(2, Eval("(int)k", V("k", Kind.Laser)));
        Assert.Equal(Kind.Laser, Eval($"({Here}.Kind)2", V("a", 0)));
        Assert.Equal(7m, Eval("(decimal)a", V("a", 7)));
        Assert.Equal(5, Eval("(int)n", V<int?>("n", 5)));
    }

    [Fact]
    public void Parentheses_ShouldBeACast_OnlyWhereCSharpReadsOne()
    {
        Assert.Equal(-7, Eval("(int)-a", V("a", 7L)));
        Assert.Equal(5, Eval("(a) - b", V("a", 7), V("b", 2)));
        Assert.Equal(true, Eval("(a < b)", V("a", 1), V("b", 2)));
        Assert.Equal(true, Eval("(a < b) == flag", V("a", 1), V("b", 2), V("flag", true)));
        Assert.Equal(true, Eval("(a.Size < b.Size && b.Size > a.Size)", V("a", new Plain { Size = 1 }), V("b", new Plain { Size = 2 })));
        Assert.Equal(false, Eval("(bool)!flag", V("flag", true)));
        Assert.Equal(17, Eval("(a + b) * (a - b) + 4 * a", V("a", 3), V("b", 2)));
    }

    // ==== Forms that are not accepted ====

    [Theory]
    [InlineData("a = 1", "'a' cannot be assigned")]
    [InlineData("a += 1", "'a' cannot be assigned")]
    [InlineData("a++", "'a' cannot be assigned")]
    [InlineData("a &= 1", "Bitwise operator '&' is not supported")]
    [InlineData("a & 1", "Bitwise operator '&' is not supported")]
    [InlineData("a | 1", "Bitwise operator '|' is not supported")]
    [InlineData("a << 1", "Shift operators are not supported")]
    [InlineData("x => x", "A lambda is only accepted as an argument of a method call")]
    [InlineData("$\"{a}\"", "String interpolation is not supported")]
    [InlineData("a +", "Unexpected end of expression")]
    [InlineData("a 1", "Unexpected '1'")]
    public void Compile_ShouldSayWhatIsNotSupported(string expression, string reason)
    {
        Assert.Contains(reason, Rejected(expression, V("a", 1), V("x", 1)));
    }

    [Fact]
    public void Compile_ShouldReportTheOperatorPosition_ForTypeErrors()
    {
        Assert.Contains("column 3", Rejected("a && 1", V("a", true)));
    }

    // ==== Mock types of the observed code ====

    private enum Kind
    {
        None,
        Cannon,
        Laser,
    }

    private class Plain
    {
        public int Size { get; init; }

        public string? Name { get; init; }

        public Plain? Child { get; init; }

        public List<int>? Items { get; init; }
    }

    private sealed class Derived : Plain
    {
        public int Extra => 5;
    }

    private sealed class CountingParent
    {
        private readonly Plain _child = new() { Name = "child" };

        public int Reads { get; private set; }

        public Plain Child
        {
            get
            {
                Reads++;
                return _child;
            }
        }
    }

    private readonly struct Bare;

    private sealed record Money(int Amount)
    {
        public static Money operator +(Money left, Money right) => new(left.Amount + right.Amount);
    }

    private sealed class FakeUnityObject
    {
        public bool Destroyed { get; init; }

        public static bool operator ==(FakeUnityObject? left, FakeUnityObject? right) =>
            ReferenceEquals(left, right) || (right is null && left!.Destroyed) || (left is null && right!.Destroyed);

        public static bool operator !=(FakeUnityObject? left, FakeUnityObject? right) => !(left == right);

        public override bool Equals(object? obj) => ReferenceEquals(this, obj);

        public override int GetHashCode() => 0;
    }
}
