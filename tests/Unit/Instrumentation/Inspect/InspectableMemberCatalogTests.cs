using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;
using TraceValueExpressionCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;
using TraceValueExpressionCompilationStatus = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationStatus;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Inspect;

/// <summary>Name lookup of non-public members: expansion and expressions follow the same rules (InspectableMemberCatalog).</summary>
public sealed class InspectableMemberCatalogTests
{
    private static readonly TraceValueExpressionCompiler Compiler = new(new ClrTypeNameResolver());

    private static readonly TraceValueInspectionService Inspection = new(new ClrTypeNameResolver());

    private const string Here = "RealtimeDebugger.Tests.Unit.Instrumentation.Inspect.InspectableMemberCatalogTests";

    private static IReadOnlyList<TraceValueNode> Expand(object target) =>
        Inspection.BuildEvaluationNode("x", TraceValueEvaluation.Ok(target), target.GetType()).Children;

    /// <summary>Compiles and evaluates an expression and returns the expanded node (the path of Inspect and Watch Expression).</summary>
    private static TraceValueNode Inspect(string expression, Type staticType, object target)
    {
        var result = Compile(expression, staticType);
        Assert.True(result.IsAccepted, $"{expression} → {result.Status}: {result.ErrorSummary}");
        var compiled = result.Compiled!;
        var evaluation = compiled.Evaluate([target]);
        Assert.True(evaluation.Status == TraceValueEvaluationStatus.Ok, $"{expression} → {evaluation.Status}: {evaluation.Detail}");
        return Inspection.BuildEvaluationNode(expression, evaluation, compiled.ResultType);
    }

    /// <summary>Passes an expanded node over the wire into the shape the UI receives.</summary>
    private static VariableNode OverTheWire(TraceValueNode node) =>
        VariableNodeConverter.ConvertVariableNode(TraceValueNodeMessageConverter.ConvertVariableNode(node));

    /// <summary>Turning a child shown by expansion into an expression by the same rules as the UI, then compiling and evaluating it, gives the same value. Beyond the second level the UI runs Inspect with this expression, so it follows down to depth.</summary>
    private static void AssertEveryChildIsReachable(string expression, Type staticType, object target, int depth)
    {
        var owner = OverTheWire(Inspect(expression, staticType, target));
        foreach (var child in owner.Children)
        {
            var childExpression = ValueNode.ChildExpression(expression, child, owner.ChildCastTypeName);
            var reached = Inspect(childExpression, staticType, target);
            Assert.Equal(child.Summary, reached.Summary);
            if (depth > 1 && reached.Kind == TraceValueKind.Object)
            {
                AssertEveryChildIsReachable(childExpression, staticType, target, depth - 1);
            }
        }
    }

    /// <summary>
    /// An element that an index or key cannot point at is reachable by an expression that points by position (<c>x.ElementAt(2)</c>). If the static type of the parent expression does not have <c>IEnumerable&lt;T&gt;</c>, the parent is cast,
    /// and a sequence whose <c>T</c> cannot be narrowed to one has <c>Cast&lt;object&gt;()</c> inserted. In every shape, compiling the child expression built by the UI gives the same value.
    /// </summary>
    [Theory]
    [MemberData(nameof(SequencesWithoutIndex))]
    public void ElementsWithoutIndex_ShouldBeReachableByPosition(string label, object target, Type staticType, string[] names, string castTypeName)
    {
        var result = Compile("x", staticType);
        var evaluation = result.Compiled!.Evaluate([target]);
        var owner = OverTheWire(Inspection.BuildEvaluationNode("x", evaluation, staticType, new TraceValueExtent(1, 10, 256), out _));

        Assert.True(names.SequenceEqual(owner.Children.Select(child => child.Name)), $"{label}: {string.Join(" | ", owner.Children.Select(child => child.Name))}");
        Assert.Equal(castTypeName, owner.ChildCastTypeName);
        foreach (var child in owner.Children)
        {
            var childExpression = ValueNode.ChildExpression("x", child, owner.ChildCastTypeName);
            // The name instrumentation gives passes the UI's check before saving to the configuration (the traversal shape). The text exists in two places, instrumentation and the UI, so they are compared here.
            Assert.True(TraversalExpressionShape.IsTraversal(childExpression), $"{label}: {childExpression} is not a traversal");
            var reached = Inspect(childExpression, staticType, target);
            Assert.True(child.Summary == reached.Summary, $"{label}: {childExpression} → {reached.Summary} (expected {child.Summary})");
            // Members under an element (Key and Value of a key-value pair) are also reachable by the same rules.
            AssertEveryChildIsReachable(childExpression, staticType, target, depth: 1);
        }
    }

    public static TheoryData<string, object, Type, string[], string> SequencesWithoutIndex()
    {
        var set = new HashSet<string> { "a", "b" };
        var mixed = new Dictionary<object, int> { [new SampleRecord("k", 1)] = 10, [7] = 40 };
        var table = new System.Collections.Hashtable { [new SampleRecord("k", 1)] = 10 };
        var queue = new System.Collections.Queue(new object[] { "p", 2 });
        var shifted = Array.CreateInstance(typeof(int), [2, 2], [1, 1]);
        shifted.SetValue(5, 1, 1);
        string[] two = ["ElementAt(0)", "ElementAt(1)"];
        string[] twoCast = ["Cast<object>().ElementAt(0)", "Cast<object>().ElementAt(1)"];
        return new TheoryData<string, object, Type, string[], string>
        {
            { "HashSet", set, typeof(HashSet<string>), two, "" },
            { "HashSet as object", set, typeof(object), two, "System.Collections.Generic.IEnumerable<string>" },
            { "iterator", Evens(4), typeof(IEnumerable<int>), two, "" },
            { "iterator as object", Evens(4), typeof(object), two, "System.Collections.Generic.IEnumerable<int>" },
            { "iterator as IEnumerable", Evens(4), typeof(System.Collections.IEnumerable), two, "System.Collections.Generic.IEnumerable<int>" },
            { "dictionary with a key that cannot be written", mixed, typeof(Dictionary<object, int>), ["ElementAt(0)", "[7]"], "" },
            { "the same dictionary as object", mixed, typeof(object), ["ElementAt(0)", "[7]"], "System.Collections.Generic.Dictionary<object, int>" },
            { "Hashtable", table, typeof(System.Collections.Hashtable), ["Cast<object>().ElementAt(0)"], "" },
            { "Hashtable as object", table, typeof(object), ["Cast<object>().ElementAt(0)"], "System.Collections.Hashtable" },
            { "non-generic Queue", queue, typeof(System.Collections.Queue), twoCast, "" },
            { "non-generic Queue as object", queue, typeof(object), twoCast, "System.Collections.IEnumerable" },
            { "two IEnumerable<T>", new TwoSequences(), typeof(TwoSequences), twoCast, "" },
            { "array with a lower bound", shifted, shifted.GetType(), [.. Enumerable.Range(0, 4).Select(i => $"Cast<object>().ElementAt({i})")], "" },
        };
    }

    private static IEnumerable<int> Evens(int below)
    {
        for (var i = 0; i < below; i += 2)
        {
            yield return i;
        }
    }

    /// <summary>A type that has two <c>IEnumerable&lt;T&gt;</c> (type inference of the expression cannot narrow <c>T</c> to one).</summary>
    private sealed class TwoSequences : IEnumerable<int>, IEnumerable<string>
    {
        IEnumerator<int> IEnumerable<int>.GetEnumerator() => ((IEnumerable<int>)[1, 2]).GetEnumerator();

        IEnumerator<string> IEnumerable<string>.GetEnumerator() => ((IEnumerable<string>)["a", "b"]).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => ((IEnumerable<int>)this).GetEnumerator();
    }

    private static TraceValueExpressionCompilationResult Compile(string expression, Type type) =>
        Compiler.Compile(3, expression, [ExpressionScopeVariable.Resolved("x", type)]);

    private static object? Evaluate(string expression, object target)
    {
        var result = Compile(expression, target.GetType());
        Assert.True(result.IsAccepted, $"{result.Status}: {result.ErrorSummary}");
        return result.Compiled!.Evaluate([target]).Value;
    }

    [Fact]
    public void Expand_ShouldShowNonPublicMembers_AfterPublicOnes()
    {
        var children = Expand(new Component());

        // public (Name) → non-public in name order. The backing fields of auto properties and events do not appear.
        Assert.Equal(["Name", "Counter", "InternalValue", "Title", "_baseCount", "_count", "_shadowed"], children.Select(child => child.Name));
        // Non-public children are marked, and after passing over the wire the UI groups them under "Non-Public members".
        Assert.Equal([false, true, true, true, true, true, true], children.Select(child => child.IsNonPublic));
        Assert.True(TraceValueNodeMessageConverter.ConvertVariableNode(children[1]).NonPublic);
    }

    [Fact]
    public void Expand_ShouldShowOnlyMostDerived_WhenBaseMemberIsHidden()
    {
        var shadowed = Assert.Single(Expand(new Component()), child => child.Name == "_shadowed");

        Assert.Equal("derived", shadowed.Summary);
        Assert.Equal("derived", Evaluate("x._shadowed", new Component()));
    }

    [Fact]
    public void Compile_ShouldResolveNonPublicFieldsAndProperties()
    {
        var component = new Component();

        Assert.Equal(42, Evaluate("x._count", component));
        Assert.Equal(43, Evaluate("x.Counter", component));
        Assert.Equal(1, Evaluate("x._baseCount", component));
        Assert.Equal("base-title", Evaluate("x.Title", component));
        Assert.Equal(3, Evaluate("x.InternalValue", component));
    }

    [Fact]
    public void Compile_ShouldNotBindEventBackingField()
    {
        // The backing field of a field-like event has the same name as the event, and its value is a delegate. It is not shown in expansion and not bound in expressions.
        var eventField = Compile("x.Changed", typeof(Component));

        Assert.Equal(TraceValueExpressionCompilationStatus.ParseError, eventField.Status);
    }

    [Fact]
    public void PrimaryConstructorCapture_ShouldUseTheParameterName()
    {
        var captured = new PrimaryCtor(5);

        var child = Assert.Single(Expand(captured));
        Assert.Equal("seed", child.Name);
        Assert.Equal("5", child.Summary);
        Assert.Equal(5, Evaluate("x.seed", captured));
    }

    [Fact]
    public void EveryExpandedChild_ShouldCompileAsAnExpression_WithTheSameValue()
    {
        // "Every child shown by expansion is reachable by an expression": the child's name as an expression compiles and gives the same value (summary).
        // Children of a sequence are elements, and their names ([0], ["a"], [1, 0]) are appended as they are to the parent expression. Members are joined with `.` (the same rule as the UI's child expressions).
        object[] targets =
        [
            new Component(),
            new PrimaryCtor(7),
            new List<int> { 1, 2 },
            new Dictionary<string, int> { ["a"] = 1 },
            new Dictionary<long, string> { [5] = "five" },
            new Dictionary<char, bool> { ['c'] = true },
            new[] { "p", "q" },
            new int[2, 2] { { 1, 2 }, { 3, 4 } },
            new SampleRecord("r", 1),
        ];

        foreach (var target in targets)
        {
            var children = Expand(target);
            Assert.NotEmpty(children);
            foreach (var child in children)
            {
                var value = Evaluate(child.Name.StartsWith('[') ? $"x{child.Name}" : $"x.{child.Name}", target);
                Assert.Equal(child.Summary, TraceValueNode.From(child.Name, value).Summary);
            }
        }
    }

    // ==== When the static type and the actual type differ ====

    // Base, interface, object, boxing of a value type, generics, anonymous type (a type that cannot be written in C#), a member on the way typed as the base, override.
    public static TheoryData<Type, object> MismatchedTypes() => new()
    {
        { typeof(BaseComponent), new Component() },
        { typeof(INamed), new Component() },
        { typeof(object), new Component() },
        { typeof(object), new Point(1, 2) },
        { typeof(IEnumerable<int>), new List<int> { 1, 2 } },
        { typeof(object), new { Score = 5, Part = new Component() } },
        { typeof(object), new Holder() },
        { typeof(Animal), new Dog() },
    };

    [Theory]
    [MemberData(nameof(MismatchedTypes))]
    public void EveryExpandedChild_ShouldBeReachable_WhenTheStaticTypeDiffersFromTheObject(Type staticType, object target)
    {
        // "Every child shown by expansion is reachable by an expression", also when static type ≠ actual type. Child expressions are built by the same rules as the UI (ValueNode.ChildExpression), followed down to grandchildren.
        AssertEveryChildIsReachable("x", staticType, target, depth: 2);
    }

    [Fact]
    public void ChildExpression_ShouldCastOnlyTheMembersTheStaticTypeCannotBind()
    {
        var owner = OverTheWire(Inspect("x", typeof(BaseComponent), new Component()));
        string ExpressionOf(string name) => ValueNode.ChildExpression("x", owner.Children.Single(child => child.Name == name), owner.ChildCastTypeName);

        Assert.Equal($"{Here}.Component", owner.ChildCastTypeName);
        // Members that exist only in the derived type, and _shadowed, which becomes another member by name hiding, are cast. Base members stay as they are.
        Assert.Equal($"(({Here}.Component)x)._count", ExpressionOf("_count"));
        Assert.Equal($"(({Here}.Component)x)._shadowed", ExpressionOf("_shadowed"));
        Assert.Equal("x._baseCount", ExpressionOf("_baseCount"));
        Assert.Equal("x.Title", ExpressionOf("Title"));
    }

    [Fact]
    public void ChildExpression_ShouldNotCast_WhenTheOverrideIsReachedThroughTheBase()
    {
        // An overridden property reaches the same getter even when bound from the base.
        var owner = OverTheWire(Inspect("x", typeof(Animal), new Dog()));

        Assert.False(owner.Children.Single(child => child.Name == "Sound").NeedsCast);
        Assert.True(owner.Children.Single(child => child.Name == "Legs").NeedsCast);
    }

    [Fact]
    public void Expand_ShouldNotMarkAnyChild_WhenTheStaticTypeIsTheObjectsType()
    {
        var node = OverTheWire(Inspect("x", typeof(Component), new Component()));

        Assert.Equal(string.Empty, node.ChildCastTypeName);
        Assert.DoesNotContain(node.Children, child => child.NeedsCast);
    }

    [Fact]
    public void ChildCastTypeName_ShouldBeAStringLiteral_ForTypesCSharpCannotName()
    {
        var anonymous = new { Score = 5 };

        var node = Inspect("x", typeof(object), anonymous);

        Assert.StartsWith("\"<>f__AnonymousType", node.ChildCastTypeName);
        Assert.EndsWith("\"", node.ChildCastTypeName);
    }

    // ==== Mock types of the observed code ====
#pragma warning disable CS0067, CS0169, CS0414, CS0649 // Members placed only to be observed

    private interface INamed
    {
        string Name { get; }
    }

    private readonly record struct Point(int X, int Y);

    private sealed class Holder
    {
        public BaseComponent Part { get; } = new Component();
    }

    private class Animal
    {
        public virtual string Sound => "...";
    }

    private sealed class Dog : Animal
    {
        public override string Sound => "woof";

        public int Legs => 4;
    }

    private class BaseComponent
    {
        private int _baseCount = 1;

        private string _shadowed = "base";

        protected string Title { get; set; } = "base-title";
    }

    private sealed class Component : BaseComponent, INamed
    {
        private int _count = 42;

        private string _shadowed = "derived";

        internal int InternalValue = 3;

        public string Name { get; set; } = "home";

        public event EventHandler? Changed;

        private int Counter => _count + 1;
    }

    private sealed class PrimaryCtor(int seed)
    {
        public int Doubled() => seed * 2;
    }

    private sealed record SampleRecord(string Label, int Order);
#pragma warning restore CS0067, CS0169, CS0414, CS0649
}
