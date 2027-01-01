using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions;

/// <summary>
/// Lambdas in expressions and <c>System.Linq.Enumerable</c>: the same method as when written in C# is chosen with the same value, and forms that cannot be decided are rejected with a reason.
/// The step limit counts only the steps of walking the sequences passed to <c>Enumerable</c>.
/// </summary>
public sealed class TraceValueExpressionLambdaTests
{
    private const string Here = "RealtimeDebugger.Tests.Unit.Instrumentation.Trace.Expressions.TraceValueExpressionLambdaTests";

    private static readonly TraceValueExpressionCompiler Compiler = new(new ClrTypeNameResolver());

    private static readonly List<Claim> Claims =
    [
        new("role", "admin", new Subject("alice")),
        new("name", "Alice", null),
        new("role", "editor", new Subject("bob")),
        new("email", "a@example.com", null),
    ];

    private static readonly List<Order> Orders =
    [
        new("a", "tea", 120, 1.5m, 0.25, ["hot", "leaf"]),
        new("b", "coffee", 300, 2.25m, 0.5, ["hot"]),
        new("c", "water", 80, 0.5m, 0.125, []),
    ];

    private static (string Name, Type Type, object? Value) V<T>(string name, T value) => (name, typeof(T), value);

    private static TraceValueExpressionCompilationResult Compile(string expression, int steps, params (string Name, Type Type, object? Value)[] variables) =>
        Compiler.Compile(3, expression, variables.Select(v => ExpressionScopeVariable.Resolved(v.Name, v.Type)).ToArray(), steps);

    private static TraceValueEvaluation Run(string expression, int steps, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, steps, variables);
        Assert.True(result.IsAccepted, $"{expression} → {result.Status}: {result.ErrorSummary}");
        return result.Compiled!.Evaluate(variables.Select(v => v.Value).ToArray());
    }

    private static object? Eval(string expression, params (string Name, Type Type, object? Value)[] variables) =>
        EvalWithin(TraceValueStepBudget.DefaultLimit, expression, variables);

    private static object? EvalWithin(int steps, string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var evaluation = Run(expression, steps, variables);
        Assert.True(evaluation.Status == TraceValueEvaluationStatus.Ok, $"{expression} → {evaluation.Status}: {evaluation.Detail}");
        return evaluation.Value;
    }

    private static T[] Items<T>(string expression, params (string Name, Type Type, object? Value)[] variables) =>
        Assert.IsAssignableFrom<IEnumerable<T>>(Eval(expression, variables)).ToArray();

    private static string Rejected(string expression, params (string Name, Type Type, object? Value)[] variables)
    {
        var result = Compile(expression, TraceValueStepBudget.DefaultLimit, variables);
        Assert.False(result.IsAccepted, $"{expression} should be rejected");
        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, result.Status);
        return result.ErrorSummary;
    }

    // ==== Lambdas and the extension form ====

    [Fact]
    public void Lambda_ShouldSelectAndCount_LikeCSharp()
    {
        var claims = V("claims", Claims);

        Assert.Equal(Claims.Where(c => c.Type == "role").ToArray(), Items<Claim>("claims.Where(c => c.Type == \"role\")", claims));
        Assert.Equal(Claims.Count(c => c.Type == "role"), Eval("claims.Count(c => c.Type == \"role\")", claims));
        Assert.Equal("admin", Eval("claims.First(c => c.Type == \"role\").Value", claims));
        Assert.Equal(Claims.Select(c => c.Value).ToArray(), Items<string>("claims.Select(c => c.Value)", claims));
        Assert.Equal(true, Eval("claims.Any(c => c.Value.StartsWith(\"A\"))", claims));
        Assert.Equal(false, Eval("claims.All(c => c.Type == \"role\")", claims));
        Assert.Null(Eval("claims.FirstOrDefault(c => c.Type == \"none\")", claims));
        Assert.Equal(new[] { "admin", "editor" }, Items<string>("claims.Where(c => c.Type == \"role\").Select(c => c.Value)", claims));
    }

    [Fact]
    public void ExtensionForm_ShouldCallEnumerable_WhenTheTypeHasNoSuchMethod()
    {
        var list = V("list", new List<int> { 5, 6, 7, 8 });
        IEnumerable<int> lazy = Evens();

        Assert.Equal(4, Eval("list.Count()", list));
        Assert.Equal(4, Eval("list.Count", list));
        Assert.Equal(7, Eval("list.ElementAt(2)", list));
        Assert.Equal(new[] { 7, 8 }, Items<int>("list.Skip(2)", list));
        Assert.Equal(new[] { 7, 8 }, Items<int>("list.TakeLast(2)", list));
        Assert.Equal(26, Eval("list.Sum()", list));
        Assert.Equal(8, Eval("list.Max()", list));
        Assert.Equal(4, Eval("lazy.ElementAt(2)", V("lazy", lazy)));
        Assert.Equal(new[] { 'b', 'b' }, Items<char>("text.Where(c => c == 'b')", V("text", "abcb")));
        Assert.Equal(2, Eval("map.Count(p => p.Value > 1)", V("map", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 })));
        Assert.Equal(new[] { 3 }, Items<int>("array.Where(x => x > 2)", V("array", new[] { 1, 2, 3 })));
    }

    [Fact]
    public void ExtensionForm_ShouldPreferTheInstanceMethod()
    {
        var list = new List<int> { 3, 1, 2 };

        // For List<T>.Contains and Reverse (returns no value), the method of the type comes first (the same as C#).
        Assert.Equal(true, Eval("list.Contains(2)", V("list", list)));
        Assert.Equal(TraceValueKindOfVoid, Eval("list.Reverse()", V("list", list))?.GetType().Name);
        Assert.Equal(new[] { 2, 1, 3 }, list);
        Assert.Equal(true, Eval("set.Contains(2)", V<IEnumerable<int>>("set", new HashSet<int> { 2 })));
    }

    private const string TraceValueKindOfVoid = "TraceValueNoValue";

    [Fact]
    public void StaticForm_ShouldAcceptLambdas()
    {
        var xs = V("xs", new[] { 1, 2, 3 });

        Assert.Equal(new[] { 2, 3 }, Items<int>("System.Linq.Enumerable.Where(xs, x => x > 1)", xs));
        Assert.Equal(new[] { 0, 1, 2 }, Items<int>("System.Linq.Enumerable.Range(0, 3)"));
        Assert.Equal(2, Eval("System.Linq.Enumerable.Count(xs, x => x > 1)", xs));
    }

    [Fact]
    public void TypeArguments_ShouldBeWrittenOrInferred()
    {
        var shapes = V("shapes", new List<Shape> { new Circle(), new Square(), new Circle() });

        Assert.Equal(2, Eval($"shapes.OfType<{Here}.Circle>().Count()", shapes));
        Assert.Equal(3, Eval($"shapes.Cast<{Here}.Shape>().Count()", shapes));
        Assert.Equal(new[] { "circle", "square", "circle" }, Items<string>($"shapes.Select<{Here}.Shape, string>(s => s.Name)", shapes));
        Assert.Equal(new[] { 6, 6, 6 }, Items<int>("shapes.Select(s => s.Name.Length)", shapes));
    }

    // ==== Narrowing the overloads to one ====

    [Fact]
    public void Overload_ShouldFollowTheBodyType()
    {
        var orders = V("orders", Orders);

        Assert.Equal(Orders.Sum(o => o.Price), Eval("orders.Sum(o => o.Price)", orders));
        Assert.Equal(Orders.Sum(o => o.Cost), Eval("orders.Sum(o => o.Cost)", orders));
        Assert.Equal(Orders.Sum(o => o.Rate), Eval("orders.Sum(o => o.Rate)", orders));
        Assert.Equal(Orders.Average(o => o.Price), Eval("orders.Average(o => o.Price)", orders));
        Assert.Equal(Orders.Max(o => o.Price), Eval("orders.Max(o => o.Price)", orders));
        Assert.Equal(Orders.Min(o => o.Cost), Eval("orders.Min(o => o.Cost)", orders));
        Assert.Equal(Orders.Max(o => o.Name), Eval("orders.Max(o => o.Name)", orders));
        Assert.Equal(Orders.Sum(o => (long)o.Price), Eval("orders.Sum(o => (long)o.Price)", orders));
        Assert.Equal(Orders.Sum(o => o.Discount), Eval("orders.Sum(o => o.Discount)", orders));
    }

    [Fact]
    public void Overload_ShouldFollowTheLambdaParameterCount_AndLaterLambdas()
    {
        var orders = V("orders", Orders);
        var xs = V("xs", new[] { 1, 2, 3 });

        Assert.Equal(new[] { 1, 3, 5 }, Items<int>("xs.Select((x, i) => x + i)", xs));
        Assert.Equal(new[] { 2, 3 }, Items<int>("xs.Where((x, i) => i > 0)", xs));
        Assert.Equal(6, Eval("xs.Aggregate((a, b) => a + b)", xs));
        Assert.Equal(16, Eval("xs.Aggregate(10, (acc, x) => acc + x)", xs));
        Assert.Equal("water", Eval("orders.OrderBy(o => o.Price).First().Name", orders));
        Assert.Equal("coffee", Eval("orders.OrderByDescending(o => o.Price).ThenBy(o => o.Name).First().Name", orders));
        Assert.Equal("tea", Eval("orders.ToDictionary(o => o.Id, o => o.Name)[\"a\"]", orders));
        Assert.Equal(3, Eval("orders.SelectMany(o => o.Tags).Count()", orders));
        Assert.Equal(new[] { "tea:hot", "tea:leaf", "coffee:hot" }, Items<string>("orders.SelectMany(o => o.Tags, (o, t) => o.Name + \":\" + t)", orders));
        Assert.Equal(2, Eval("orders.GroupBy(o => o.Tags.Count > 0).Count()", orders));
        Assert.Equal(new[] { 2, 1 }, Items<int>("orders.GroupBy(o => o.Tags.Count > 0, (key, group) => group.Count())", orders));
        Assert.Equal(new[] { 11, 22, 33 }, Items<int>("xs.Zip(ys, (x, y) => x + y)", xs, V("ys", new[] { 10, 20, 30 })));
        Assert.Equal(
            Orders.Join(new[] { 1, 2, 3 }, o => o.Name.Length - 2, x => x, (o, x) => o.Name + "=" + x).ToArray(),
            Items<string>("orders.Join(xs, o => o.Name.Length - 2, x => x, (o, x) => o.Name + \"=\" + x)", orders, xs));
    }

    // ==== What can be written in the body ====

    [Fact]
    public void LambdaBody_ShouldUseOuterVariables_AndNestedLambdas()
    {
        var orders = V("orders", Orders);

        Assert.Equal(2, Eval("orders.Count(o => o.Price > threshold)", orders, V("threshold", 100)));
        Assert.Equal(2, Eval("orders.Count(o => o.Tags.Any(t => t == tag))", orders, V("tag", "hot")));
        Assert.Equal(1, Eval("orders.Count(o => o.Tags.Any(t => t.Length > o.Name.Length))", orders));
        Assert.Equal(new[] { "alice", "(none)", "bob", "(none)" }, Items<string>("claims.Select(c => c.Subject?.Name ?? \"(none)\")", V("claims", Claims)));
        Assert.Equal(new[] { "big", "big", "small" }, Items<string>("orders.Select(o => o.Price > 100 ? \"big\" : \"small\")", orders));
    }

    [Fact]
    public void LambdaParameter_ShouldShadowALocalOfTheSameName()
    {
        // The same as C# 8 and later (an error up to 7.3). claims.Where(c => …) can be written even at a statement that has a variable c.
        Assert.Equal(2, Eval("claims.Count(c => c.Type == \"role\")", V("claims", Claims), V("c", 42)));
        Assert.Equal(44, Eval("c + claims.Count(c => c.Type == \"role\")", V("claims", Claims), V("c", 42)));
    }

    [Fact]
    public void Lambda_ShouldBePassedToAnyMethodThatTakesADelegate()
    {
        var list = V("list", new List<int> { 1, 2, 3, 4 });
        var counter = new Counter();

        Assert.Equal(3, Eval("list.Find(x => x > 2)", list));
        Assert.Equal(true, Eval("list.Exists(x => x == 4)", list));
        Assert.Equal(new[] { 2, 4 }, Items<int>("list.FindAll(x => x % 2 == 0)", list));
        Eval("list.ForEach(x => counter.Add(x))", list, V("counter", counter));
        Assert.Equal(10, counter.Total);
        Assert.Equal(7, Eval($"{Here}.Apply(3, x => x + 4)"));
        Assert.Equal(5, Eval($"{Here}.Run(() => 5)"));
    }

    [Fact]
    public void Lambda_ShouldReportANullInsideTheBody_AsIntermediateNull()
    {
        var evaluation = Run("claims.Count(c => c.Subject.Name == \"alice\")", TraceValueStepBudget.DefaultLimit, V("claims", Claims));

        Assert.Equal(TraceValueEvaluationStatus.IntermediateNull, evaluation.Status);
    }

    // ==== Rejection ====

    [Fact]
    public void Lambda_ShouldBeRejected_OutsideACallArgument()
    {
        Assert.Contains("only accepted as an argument of a method call", Rejected("x => x"));
        Assert.Contains("only accepted as an argument of a method call", Rejected("(x, y) => x", V("xs", new[] { 1 })));
        Assert.Contains("only accepted as an argument of a method call", Rejected("xs[x => x]", V("xs", new[] { 1 })));
    }

    [Fact]
    public void Lambda_ShouldBeRejected_WhenItsParameterTypesAreNotFixed()
    {
        var xs = V("xs", new[] { 1, 2, 3 });

        // The receiving side is not a delegate, no delegate has a matching number of parameters, or the type is determined only by an argument to the right.
        Assert.Contains("parameter types of this lambda cannot be determined", Rejected("text.Contains(c => c)", V("text", "abc")));
        Assert.Contains("parameter types of this lambda cannot be determined", Rejected("xs.Where((a, b, c) => true)", xs));
        Assert.Contains("parameter types of this lambda cannot be determined", Rejected($"{Here}.Late(x => x, 3)"));
    }

    [Fact]
    public void Lambda_ShouldBeRejected_WithTheReasonInsideTheBody()
    {
        var claims = V("claims", Claims);

        Assert.Contains("No property or field 'Nope'", Rejected("claims.Where(c => c.Nope == 1)", claims));
        Assert.Contains("No overload of 'Enumerable.Where' accepts (List`1, lambda returning String)", Rejected("claims.Where(c => c.Value)", claims));
        Assert.Contains("is used more than once", Rejected("claims.Select((c, c) => c)", claims));
    }

    [Fact]
    public void ExtensionForm_ShouldBeRejected_ForOtherExtensionClasses()
    {
        var message = Rejected("text.Shout()", V("text", "abc"));

        Assert.Contains("No method 'Shout' exists in type 'String'", message);
        Assert.Contains("written in the static form", message);
        Assert.Equal("ABC!", Eval($"{Here}Extensions.Shout(text)", V("text", "abc")));
    }

    [Fact]
    public void ExtensionForm_ShouldBeRejected_WhenTheReceiverIsNotASequence()
    {
        var message = Rejected("order.Count()", V("order", Orders[0]));

        Assert.Contains("No method 'Count' exists in type 'Order'", message);
        Assert.Contains("System.Linq.Enumerable.Count does not apply", message);
    }

    [Fact]
    public void UnsupportedLambdaForms_ShouldBeRejected()
    {
        var xs = V("xs", new[] { 1, 2, 3 });

        Rejected("xs.Where((int x) => x > 1)", xs);
        Assert.Contains("Braces are not supported", Rejected("xs.Where(x => { return x > 1; })", xs));
    }

    // ==== Step limit ====

    [Fact]
    public void Steps_ShouldStopAnEvaluationThatWalksTooFar()
    {
        var big = V("big", Enumerable.Range(0, 20_000).ToList());

        var stopped = Run("big.Count(x => x >= 0)", TraceValueStepBudget.DefaultLimit, big);
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, stopped.Status);
        Assert.Contains("10000", stopped.Detail);

        Assert.Equal(20_000, EvalWithin(50_000, "big.Count(x => x >= 0)", big));
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("naturals.Count()", 1_000, V("naturals", Naturals())).Status);
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("System.Linq.Enumerable.Range(0, 100000).Count(x => x % 2 == 0)", 1_000).Status);
    }

    [Fact]
    public void Steps_ShouldNotCountWhatIsReadByCountOrIndex()
    {
        var big = V("big", Enumerable.Range(0, 20_000).ToList());
        var set = V("set", new HashSet<int>(Enumerable.Range(0, 20_000)));

        // Even with a step limit of 1, what can be taken by count or index is taken (the wrapper passes IList<T> and ICollection<T> through as they are).
        Assert.Equal(20_000, EvalWithin(1, "big.Count()", big));
        Assert.Equal(15_000, EvalWithin(1, "big.ElementAt(15000)", big));
        Assert.Equal(19_999, EvalWithin(1, "big.Last()", big));
        Assert.Equal(20_000, EvalWithin(1, "set.Count()", set));
        Assert.Equal(true, EvalWithin(1, "set.Contains(19999)", V<IEnumerable<int>>("set", (HashSet<int>)set.Value!)));
        Assert.Equal(0, EvalWithin(1, "big.First()", big));
        Assert.Equal(199_945, EvalWithin(100, "big.TakeLast(10).Sum()", big));
    }

    [Fact]
    public void TakeLast_ShouldReadListsByIndex_AndWalkOtherSequences_LikeEnumerable()
    {
        var big = Enumerable.Range(0, 20_000).ToList();
        var list = V("big", big);
        var array = V("array", big.ToArray());
        var lazy = V<IEnumerable<int>>("lazy", big.Where(x => true));

        // For a sequence readable by index, only the part at the end is read (the step limit is not hit even in Unity, where the platform's TakeLast walks from the head). What is read is counted.
        Assert.Equal(big.TakeLast(10).Sum(), EvalWithin(10, "big.TakeLast(10).Sum()", list));
        Assert.Equal(big.TakeLast(3).ToArray(), Assert.IsAssignableFrom<IEnumerable<int>>(EvalWithin(10, "array.TakeLast(3).ToArray()", array)));
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("big.TakeLast(10).Sum()", 9, list).Status);
        Assert.Equal(big.Count, EvalWithin(20_000, "big.TakeLast(50000).Count()", list));
        Assert.Equal(0, EvalWithin(1, "big.TakeLast(0).Count()", list));
        Assert.Equal(0, EvalWithin(1, "big.TakeLast(-1).Count()", list));

        // Other sequences are walked (what is walked is counted only once). It is not counted twice even when the previous stage already counts.
        Assert.Equal(big.TakeLast(10).Sum(), EvalWithin(20_000, "lazy.TakeLast(10).Sum()", lazy));
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("lazy.TakeLast(10).Sum()", 19_999, lazy).Status);
        Assert.Equal(big.Where(x => x % 2 == 0).TakeLast(2).Sum(), EvalWithin(20_000, "big.Where(x => x % 2 == 0).TakeLast(2).Sum()", list));
        Assert.Equal(big.TakeLast(10).Where(x => x % 2 == 0).Count(), EvalWithin(10, "big.TakeLast(10).Where(x => x % 2 == 0).Count()", list));

        // null gives the same exception as C# (only that evaluation fails).
        Assert.NotEqual(TraceValueEvaluationStatus.Ok, Run("nothing.TakeLast(1).Count()", 10, V<List<int>?>("nothing", null)).Status);
    }

    [Fact]
    public void Steps_ShouldCountTheSourceOnce_AcrossAChain()
    {
        var list = V("list", Enumerable.Range(0, 6_000).ToList());

        // Even with 3 stages, only the 6,000 steps of the source are counted (counting per stage would exceed the limit of 10,000).
        Assert.Equal(6_000, EvalWithin(10_000, "list.Where(x => x >= 0).Select(x => x + 1).Count()", list));
        Assert.Equal(6_000, EvalWithin(6_000, "list.Count(x => x >= 0)", list));
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("list.Count(x => x >= 0)", 5_999, list).Status);
    }

    [Fact]
    public void Steps_ShouldBeSharedWithTheLambdaBodies()
    {
        var rows = V("rows", Enumerable.Range(0, 200).Select(_ => Enumerable.Range(0, 100).ToArray()).ToList());

        // 200 rows × 100 elements = 20,000 steps (one number together with the 200 outer steps).
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("rows.Count(r => r.Any(x => x < 0))", 10_000, rows).Status);
        Assert.Equal(0, EvalWithin(20_200, "rows.Count(r => r.Any(x => x < 0))", rows));
    }

    [Fact]
    public void Steps_ShouldAlsoCountWhileTheResultSequenceIsRead()
    {
        // An expression that returns a sequence is not walked by the evaluation. The steps taken when copying the result go into the same number.
        var taken = Assert.IsAssignableFrom<IEnumerable<long>>(EvalWithin(1_000, "naturals.Where(n => n % 2 == 0).Take(3)", V("naturals", Naturals())));
        Assert.Equal(new long[] { 0, 2, 4 }, taken.ToArray());

        var endless = Assert.IsAssignableFrom<IEnumerable<long>>(EvalWithin(1_000, "naturals.Where(n => n < 0)", V("naturals", Naturals())));
        var thrown = Assert.Throws<TraceValueStepLimitException>(() => endless.ToArray());
        Assert.Equal(1_000, thrown.Limit);
    }

    [Fact]
    public void Steps_ShouldLeaveTheSourceItself_WhenNothingWalksIt()
    {
        var list = new List<int> { 1, 2, 3 };

        Assert.Same(list, Eval("list.AsEnumerable()", V("list", list)));
        Assert.Equal(new[] { 1, 2, 3 }, Items<int>("list.ToList()", V("list", list)));
        Assert.Equal(new[] { 1, 2, 3 }, Items<int>("list.ToArray()", V("list", list)));
        // Copying in bulk (Enumerable.ToArray uses ICollection<T>.CopyTo) is counted as the number of elements.
        Assert.Equal(new[] { 1, 2, 3 }, Assert.IsType<int[]>(EvalWithin(3, "sequence.ToArray()", V<IEnumerable<int>>("sequence", list))));
        Assert.Equal(TraceValueEvaluationStatus.StepLimitReached, Run("sequence.ToArray()", 2, V<IEnumerable<int>>("sequence", list)).Status);
    }

    private static IEnumerable<int> Evens()
    {
        for (var i = 0; i < 10; i += 2)
        {
            yield return i;
        }
    }

    private static IEnumerable<long> Naturals()
    {
        for (var i = 0L; ; i++)
        {
            yield return i;
        }
    }

    private static int Apply(int value, Func<int, int> function) => function(value);

    private static int Run(Func<int> function) => function();

    private static T Late<T>(Func<T, T> function, T value) => function(value);

    private sealed record Subject(string Name);

    private sealed record Claim(string Type, string Value, Subject? Subject);

    private sealed record Order(string Id, string Name, int Price, decimal Cost, double Rate, List<string> Tags)
    {
        public int? Discount => Price > 100 ? 10 : null;
    }

    private abstract class Shape
    {
        public abstract string Name { get; }
    }

    private sealed class Circle : Shape
    {
        public override string Name => "circle";
    }

    private sealed class Square : Shape
    {
        public override string Name => "square";
    }

    private sealed class Counter
    {
        public int Total { get; private set; }

        public void Add(int value) => Total += value;
    }
}

/// <summary>An extension method that is not in <c>Enumerable</c> (it cannot be called in the extension form, and is written in the static form).</summary>
internal static class TraceValueExpressionLambdaTestsExtensions
{
    public static string Shout(this string text) => text.ToUpperInvariant() + "!";
}
