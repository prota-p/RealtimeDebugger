using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions;

/// <summary>Method calls in expressions, and expressions that start with a type name: the same method as in C# is chosen, and a call that cannot be narrowed to one or does not exist is rejected with a reason.</summary>
public sealed class TraceValueExpressionCallTests
{
    private const string Here = "RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions.TraceValueExpressionCallTests";

    private static readonly TraceValueExpressionCompiler Compiler = new(new ClrTypeNameResolver());

    private static (string Name, Type Type, object? Value) V<T>(string name, T value) => (name, typeof(T), value);

    private static TraceValueExpressionCompilationResult Compile(string expression, params (string Name, Type Type, object? Value)[] variables) =>
        Compiler.Compile(3, expression, variables.Select(v => ExpressionScopeVariable.Resolved(v.Name, v.Type)).ToArray());

    private static TraceValueEvaluation Run(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, variables);
        Assert.True(result.IsAccepted, $"{expression} → {result.Status}: {result.ErrorSummary}");
        return result.Compiled!.Evaluate(variables.Select(v => v.Value).ToArray());
    }

    private static object? Eval(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var evaluation = Run(expression, variables);
        Assert.True(evaluation.Status == TraceValueEvaluationStatus.Ok, $"{expression} → {evaluation.Status}: {evaluation.Detail}");
        return evaluation.Value;
    }

    private static string Rejected(string expression, params (string Name, Type Type, object? Value)[] variables) =>
        Rejected(expression, TraceValueExpressionCompilationStatus.ParseError, variables);

    private static string Rejected(string expression, TraceValueExpressionCompilationStatus status, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, variables);
        Assert.False(result.IsAccepted, $"{expression} should be rejected");
        Assert.Equal(status, result.Status);
        return result.ErrorSummary;
    }

    // ==== Instance methods ====

    [Fact]
    public void InstanceCall_ShouldCallPublicAndNonPublicMethods()
    {
        var order = new Order(120, "  tea ");

        Assert.Equal("tea", Eval("order.Name.Trim()", V("order", order)));
        Assert.Equal(true, Eval("order.IsExpensive()", V("order", order)));
        Assert.Equal(240, Eval("order.Scaled(2)", V("order", order)));
        Assert.Equal("TEA", Eval("order.Name.Trim().ToUpperInvariant()", V("order", order)));
        Assert.Equal(3, Eval("order.Name.Trim().Length", V("order", order)));
        Assert.Equal('t', Eval("order.Name.Trim()[0]", V("order", order)));
    }

    [Fact]
    public void InstanceCall_ShouldCallOverride_AndInheritedAndInterfaceMethods()
    {
        Shape shape = new Circle();
        IComparable<int> comparable = 5;

        Assert.Equal("circle", Eval("shape.Describe()", V("shape", shape)));
        Assert.Equal("base:circle", Eval("shape.Framed()", V("shape", shape)));
        Assert.Equal(0, Eval("c.CompareTo(5)", V("c", comparable)));
        Assert.Equal("5", Eval("c.ToString()", V("c", comparable)));
    }

    [Fact]
    public void InstanceCall_ShouldWorkOnValueTypes()
    {
        Assert.Equal("42", Eval("n.ToString()", V("n", 42)));
        Assert.Equal(1, Eval("n.CompareTo(7)", V("n", 42)));
        Assert.Equal(3.0, Eval("p.Length()", V("p", new Point(3, 0))));
        Assert.Equal(true, Eval("d.HasValue && d.Value.Equals(4)", V<int?>("d", 4)));
    }

    [Fact]
    public void InstanceCall_ShouldRunSideEffects()
    {
        // What an expression does is not restricted (side effects are the responsibility of whoever wrote the expression).
        var counter = new Counter();

        Assert.Equal(1, Eval("counter.Increment()", V("counter", counter)));
        Assert.Equal(1, counter.Value);
    }

    [Fact]
    public void NullConditionalCall_ShouldSkipTheCallOnNull()
    {
        Assert.Null(Eval("order?.Scaled(2)", V<Order?>("order", null)));
        Assert.Equal(240, Eval("order?.Scaled(2)", V<Order?>("order", new Order(120, "x"))));
        Assert.Equal(TraceValueEvaluationStatus.IntermediateNull, Run("order.Scaled(2)", V<Order?>("order", null)).Status);
    }

    // ==== How a candidate is chosen ====

    [Fact]
    public void Overload_ShouldPickTheMostSpecificParameterType()
    {
        var target = new Overloads();

        Assert.Equal("int", Eval("t.Pick(1)", V("t", target)));
        Assert.Equal("long", Eval("t.Pick(1L)", V("t", target)));
        Assert.Equal("double", Eval("t.Pick(1.5f)", V("t", target)));
        Assert.Equal("string", Eval("t.Pick(\"a\")", V("t", target)));
        Assert.Equal("object", Eval("t.Pick(t)", V("t", target)));
        Assert.Equal("int", Eval("t.Pick(b)", V("t", target), V<byte>("b", 1)));
    }

    [Fact]
    public void Overload_ShouldFillOptionalParameters_AndExpandParams()
    {
        var target = new Overloads();

        Assert.Equal("a-7", Eval("t.WithDefault(\"a\")", V("t", target)));
        Assert.Equal("a-2", Eval("t.WithDefault(\"a\", 2)", V("t", target)));
        Assert.Equal(0, Eval("t.Sum()", V("t", target)));
        Assert.Equal(6, Eval("t.Sum(1, 2, 3)", V("t", target)));
        Assert.Equal(5, Eval("t.Sum(values)", V("t", target), V("values", new[] { 2, 3 })));
        Assert.Equal("a|b", Eval("string.Join(\"|\", \"a\", \"b\")"));
    }

    [Fact]
    public void Overload_ShouldPreferNonGeneric_AndNormalFormOverParams()
    {
        var target = new Overloads();

        Assert.Equal("int", Eval("t.Mixed(1)", V("t", target)));
        Assert.Equal("generic:String", Eval("t.Mixed(\"a\")", V("t", target)));
        Assert.Equal("one", Eval("t.OneOrMany(1)", V("t", target)));
        Assert.Equal("many", Eval("t.OneOrMany(1, 2)", V("t", target)));
    }

    [Fact]
    public void Overload_ShouldRejectAmbiguousCall_WithCandidates()
    {
        var reason = Rejected("t.Ambiguous(null)", V("t", new Overloads()));

        Assert.Contains("ambiguous", reason);
        Assert.Contains("Ambiguous(System.String)", reason);
        Assert.Contains("Ambiguous(System.Uri)", reason);
        Assert.Equal("string", Eval("t.Ambiguous((string)null)", V("t", new Overloads())));
    }

    [Fact]
    public void Overload_ShouldRejectWrongArguments_RefAndOut()
    {
        var target = new Overloads();

        Assert.Contains("No overload of 'Overloads.WithDefault' accepts (Int32)", Rejected("t.WithDefault(1)", V("t", target)));
        Assert.Contains("'ref', 'out'", Rejected("t.ByRef(n)", V("t", target), V("n", 1)));
        Assert.Contains("No overload of 'Int32.TryParse'", Rejected("int.TryParse(\"1\", n)", V("n", 1)));
    }

    [Fact]
    public void Call_ShouldRejectMissingMethod_AndMethodWithoutParentheses()
    {
        var order = new Order(1, "x");

        Assert.Contains("No method 'Missing' exists in type 'Order'", Rejected("order.Missing()", V("order", order)));
        Assert.Contains("'IsExpensive' is a method. Call it with parentheses", Rejected("order.IsExpensive", V("order", order)));
        Assert.Contains("cannot be called like a method", Rejected("order.Price(1)", V("order", order)));
    }

    // ==== Type arguments ====

    [Fact]
    public void GenericCall_ShouldTakeExplicitTypeArguments_OrInferThem()
    {
        var target = new Overloads();

        Assert.Equal("Int32", Eval("t.NameOf<int>()", V("t", target)));
        Assert.Equal("List`1", Eval("t.NameOf<System.Collections.Generic.List<string>>()", V("t", target)));
        Assert.Equal(3, Eval("t.Echo(3)", V("t", target)));
        Assert.Equal("a", Eval("t.First(items)", V("t", target), V("items", new List<string> { "a", "b" })));
        Assert.Equal(2, Eval("t.First(items)", V("t", target), V("items", new[] { 2, 3 })));
        Assert.Equal(true, Eval("order.Price < limit", V("order", new Order(1, "x")), V("limit", 2)));
    }

    [Fact]
    public void GenericCall_ShouldRejectWhenTypeArgumentsCannotBeInferred()
    {
        Assert.Contains("No overload of 'Overloads.NameOf'", Rejected("t.NameOf()", V("t", new Overloads())));
    }

    [Fact]
    public void LessThanAfterMember_ShouldStayComparison()
    {
        var order = new Order(5, "x");

        Assert.Equal(true, Eval("order.Price < 10", V("order", order)));
        Assert.Equal(true, Eval("order.Price < order.Scaled(2)", V("order", order)));
        Assert.Equal(true, Eval("order.Price < a && a > (1)", V("order", order), V("a", 7)));
    }

    // ==== Expressions that start with a type name ====

    [Fact]
    public void TypeRoot_ShouldReachStaticMembers_OfKeywordAndQualifiedTypes()
    {
        Assert.Equal(int.MaxValue, Eval("int.MaxValue"));
        Assert.Equal(string.Empty, Eval("string.Empty"));
        Assert.Equal(true, Eval("string.IsNullOrEmpty(s)", V("s", "")));
        Assert.Equal(5, Eval("System.Math.Max(2, 5)"));
        Assert.Equal(2.5, Eval("System.Math.Abs(-2.5)"));
        Assert.Equal(Math.PI, Eval("System.Math.PI"));
        Assert.Equal(12, Eval("int.Parse(\"12\")"));
        Assert.Equal(DayOfWeek.Friday, Eval("System.DayOfWeek.Friday"));
        Assert.Equal(TimeSpan.FromSeconds(2), Eval("System.TimeSpan.FromSeconds(2)"));
    }

    [Fact]
    public void TypeRoot_ShouldReachNonPublicStatics_NestedTypes_AndGenericMethods()
    {
        Registry.Reset();

        Assert.Equal(3, Eval($"{Here}.Registry.Count"));
        Assert.Equal("secret", Eval($"{Here}.Registry.Hidden()"));
        Assert.Equal("inner", Eval($"{Here}.Registry.Inner.Name"));
        Assert.Equal(0, Eval("System.Array.Empty<int>().Length"));
        Assert.Equal(true, Eval("System.Linq.Enumerable.Any(items)", V("items", new List<int> { 1 })));
    }

    [Fact]
    public void TypeRoot_ShouldPreferVariableOverType()
    {
        // Variables come first (the same as C#). If there is a variable named System, it is not read as System.Math.
        Assert.Equal(1, Eval("System.Price", V("System", new Order(1, "x"))));
    }

    [Fact]
    public void TypeRoot_ShouldRejectUnknownNames_AndBareTypes()
    {
        Assert.Contains("'missing' is not a variable in scope", Rejected("missing", TraceValueExpressionCompilationStatus.UnknownVariable));
        Assert.Contains("'Sysstem.Math.Max' does not start with a type name", Rejected("Sysstem.Math.Max(1, 2)", TraceValueExpressionCompilationStatus.UnknownVariable));
        Assert.Contains("'Math' is a type, not a value", Rejected("System.Math"));
        Assert.Contains("No static method 'Nope' exists in type 'Math'", Rejected("System.Math.Nope(1)"));
        Assert.Contains("No static property, field or nested type 'Nope'", Rejected("System.Math.Nope"));
        Assert.Contains("'Max' is a method", Rejected("System.Math.Max"));
    }

    // ==== Expressions that return no value ====

    [Fact]
    public void VoidCall_ShouldRun_AndYieldNoValue()
    {
        var counter = new Counter();

        var evaluation = Run("counter.Reset(9)", V("counter", counter));

        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        Assert.Same(TraceValueNoValue.Instance, evaluation.Value);
        Assert.Equal(9, counter.Value);

        var node = TraceValueNode.FromEvaluation("counter.Reset(9)", evaluation);
        Assert.Equal(TraceValueKind.Void, node.Kind);
        Assert.Equal("System.Void", node.TypeName);
        Assert.Equal(string.Empty, node.Summary);
    }

    [Fact]
    public void VoidCall_ShouldSkipOnNull_AndBeRejectedAsOperand()
    {
        var evaluation = Run("counter?.Reset(9)", V<Counter?>("counter", null));

        Assert.Equal(TraceValueEvaluationStatus.Ok, evaluation.Status);
        Assert.Same(TraceValueNoValue.Instance, evaluation.Value);
        Rejected("counter.Reset(9) + 1", V("counter", new Counter()));
        Rejected("counter.Scaled(counter.Reset(9))", V("counter", new Counter()));
    }

    // ==== Exceptions, delegates, conversions ====

    [Fact]
    public void Call_ShouldReportThrownException_AsEvaluationThrew()
    {
        var evaluation = Run("int.Parse(s)", V("s", "x"));

        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, evaluation.Status);
        Assert.Contains("FormatException", evaluation.Detail);
    }

    [Fact]
    public void DelegateValue_ShouldBeInvocable()
    {
        Func<int, int> twice = x => x * 2;

        Assert.Equal(8, Eval("twice(4)", V("twice", twice)));
        Assert.Equal(8, Eval("twice.Invoke(4)", V("twice", twice)));
    }

    [Fact]
    public void UserDefinedConversion_ShouldApplyInCastsAndArguments()
    {
        var money = new Money(12.5m);
        var target = new Overloads();

        Assert.Equal(12.5m, Eval("(decimal)money", V("money", money)));
        Assert.Equal(12, Eval("(int)money", V("money", money)));
        Assert.Equal("decimal:12.5", Eval("t.TakesDecimal(money)", V("t", target), V("money", money)));
        Assert.Contains("No overload", Rejected("t.TakesInt(money)", V("t", target), V("money", money)));
    }

    [Fact]
    public void New_ShouldCallNonPublicConstructor()
    {
        Assert.IsType<Sealed>(Eval($"new {Here}.Sealed(1)"));
    }

    // ==== Robustness (a miswritten expression does not crash the debuggee) ====

    [Theory]
    [InlineData("1e99m")]
    [InlineData("(System.Void[])x")]
    [InlineData("System.MemoryExtensions.AsSpan(s)")]
    public void Compile_ShouldRejectInsteadOfThrowing(string expression)
    {
        var result = Compile(expression, V<object>("x", 1), V("s", "a"));

        Assert.False(result.IsAccepted, $"{expression} should be rejected");
    }

    [Fact]
    public void Compile_ShouldRejectTooLongAndTooDeepExpressions()
    {
        var deepParens = new string('(', 5000) + "a" + new string(')', 5000);
        var deepUnary = new string('!', 5000) + "b";
        var deepCalls = string.Concat(Enumerable.Repeat("a.CompareTo(", 70)) + "a" + new string(')', 70);
        var longChain = "a" + string.Concat(Enumerable.Repeat(" + a", 5000));

        Assert.Contains("too long", Compile(deepParens, V("a", 1)).ErrorSummary);
        Assert.Contains("too long", Compile(deepUnary, V("b", true)).ErrorSummary);
        Assert.Contains("too long", Compile(longChain, V("a", 1)).ErrorSummary);
        Assert.Contains("nested too deeply", Compile(deepCalls, V("a", 1)).ErrorSummary);
        Assert.Contains("nested too deeply", Compile(new string('(', 100) + "a" + new string(')', 100), V("a", 1)).ErrorSummary);
        Assert.Contains("nested too deeply", Compile(new string('!', 100) + "b", V("b", true)).ErrorSummary);
    }

    [Fact]
    public void Compile_ShouldAcceptTheLongestAllowedChains()
    {
        // Left-deep expressions at the full length limit (a + a + … and x.M().M()…) pass compilation and evaluation without exhausting the stack.
        var sum = "a" + string.Concat(Enumerable.Repeat("+a", 499));
        var calls = "s" + string.Concat(Enumerable.Repeat(".Trim()", 142));

        Assert.Equal(500, Eval(sum, V("a", 1)));
        Assert.Equal("x", Eval(calls, V("s", " x ")));
    }

    [Fact]
    public void EvaluationThrew_ShouldCutLongExceptionMessages()
    {
        var evaluation = Run("t.Fail()", V("t", new Thrower()));

        var node = TraceValueNode.FromEvaluation("t.Fail()", evaluation);

        Assert.Equal(TraceValueEvaluationStatus.EvaluationThrew, node.EvaluationStatus);
        Assert.True(node.Summary.Length < 600, $"summary length {node.Summary.Length}");
        Assert.Contains("InvalidOperationException", node.Summary);
    }

    private sealed class Thrower
    {
        public int Fail() => throw new InvalidOperationException(new string('x', 100_000));
    }

    private sealed class Order(int price, string name)
    {
        public int Price { get; } = price;

        public string Name { get; } = name;

        public bool IsExpensive() => Price > 100;

        private int Scaled(int factor) => Price * factor;
    }

    private abstract class Shape
    {
        public abstract string Describe();

        public string Framed() => "base:" + Describe();
    }

    private sealed class Circle : Shape
    {
        public override string Describe() => "circle";
    }

    private readonly struct Point(double x, double y)
    {
        public double Length() => Math.Sqrt((x * x) + (y * y));
    }

    private sealed class Counter
    {
        public int Value { get; private set; }

        public int Increment() => ++Value;

        public void Reset(int value) => Value = value;

        public int Scaled(int factor) => Value * factor;
    }

    private sealed class Overloads
    {
        public string Pick(int value) => "int";

        public string Pick(long value) => "long";

        public string Pick(double value) => "double";

        public string Pick(string value) => "string";

        public string Pick(object value) => "object";

        public string WithDefault(string text, int number = 7) => text + "-" + number;

        public int Sum(params int[] values) => values.Sum();

        public string Mixed(int value) => "int";

        public string Mixed<T>(T value) => "generic:" + typeof(T).Name;

        public string OneOrMany(int value) => "one";

        public string OneOrMany(params int[] values) => "many";

        public string Ambiguous(string value) => "string";

        public string Ambiguous(Uri value) => "uri";

        public int ByRef(ref int value) => value;

        public string NameOf<T>() => typeof(T).Name;

        public T Echo<T>(T value) => value;

        public T First<T>(IEnumerable<T> items) => items.First();

        public string TakesDecimal(decimal value) => "decimal:" + value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public string TakesInt(int value) => "int";
    }

    private static class Registry
    {
        private static int Count = 3;

        public static void Reset() => Count = 3;

        private static string Hidden() => "secret";

        public static class Inner
        {
            public const string Name = "inner";
        }
    }

    private readonly struct Money(decimal amount)
    {
        public static implicit operator decimal(Money money) => money._amount;

        public static explicit operator int(Money money) => (int)money._amount;

        private readonly decimal _amount = amount;
    }

    private sealed class Sealed
    {
        private Sealed(int value) => _ = value;
    }
}
