using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Projections;

/// <summary>Expressions composed from the row of a sequence value (`Inspect last 10 elements`, `Inspect count`): makes the expression a form that can take a postfix, and uses the same cast as the element expressions.</summary>
public sealed class SequenceQueryExpressionsTests
{
    private static readonly SequenceState Counted = new(SequenceStatus.Taken, 3, More: false);

    /// <summary>Appends as is to a chain of names, members, indexes, and calls. An expression containing an operator, a leading cast, or `new` is wrapped in parentheses.</summary>
    [Theory]
    [InlineData("items", "items.TakeLast(10)")]
    [InlineData("this.Cart.Lines", "this.Cart.Lines.TakeLast(10)")]
    [InlineData("groups[2]", "groups[2].TakeLast(10)")]
    [InlineData("grid[1, 2]", "grid[1, 2].TakeLast(10)")]
    [InlineData("xs.Where(x => x > 1 && x < 9)", "xs.Where(x => x > 1 && x < 9).TakeLast(10)")]
    [InlineData("((Shop.Cart)c).Lines", "((Shop.Cart)c).Lines.TakeLast(10)")]
    [InlineData("a ?? b", "(a ?? b).TakeLast(10)")]
    [InlineData("flag ? a : b", "(flag ? a : b).TakeLast(10)")]
    [InlineData("(Shop.Lines)x", "((Shop.Lines)x).TakeLast(10)")]
    [InlineData("new Shop.Lines(1)", "(new Shop.Lines(1)).TakeLast(10)")]
    [InlineData("map[\"a.(b)\"]", "(map[\"a.(b)\"]).TakeLast(10)")]
    public void Last_ShouldAppendToAnExpressionThatTakesAPostfix(string expression, string expected)
    {
        Assert.Equal(expected, SequenceQueryExpressions.Last(expression, Node()));
    }

    /// <summary>
    /// When `TakeLast` cannot be applied to the static type of the expression (a variable of type `object`, an untyped sequence), uses the cast type the debuggee sent for the child expressions
    /// and the `Cast&lt;object&gt;()` in the element names (the parent becomes the same as in the element expression `((Type)x).ElementAt(0)`).
    /// </summary>
    [Fact]
    public void Queries_ShouldCastTheOwner_LikeTheElementExpressions()
    {
        var typed = Node("System.Collections.Generic.IEnumerable<string>", Element("ElementAt(0)", needsCast: true));
        var untyped = Node("System.Collections.IEnumerable", Element("Cast<object>().ElementAt(0)", needsCast: true));
        var untypedStatic = Node(string.Empty, Element("Cast<object>().ElementAt(0)", needsCast: false));
        var castUnused = Node("Shop.Lines", Element("[0]", needsCast: false));

        Assert.Equal("((System.Collections.Generic.IEnumerable<string>)x).TakeLast(10)", SequenceQueryExpressions.Last("x", typed));
        Assert.Equal("((System.Collections.Generic.IEnumerable<string>)x).Count()", SequenceQueryExpressions.Count("x", typed));
        Assert.Equal("((System.Collections.IEnumerable)x).Cast<object>().TakeLast(10)", SequenceQueryExpressions.Last("x", untyped));
        Assert.Equal("table.Cast<object>().Count()", SequenceQueryExpressions.Count("table", untypedStatic));
        Assert.Equal("x.TakeLast(10)", SequenceQueryExpressions.Last("x", castUnused));
    }

    /// <summary>Counting makes sense only for a sequence with an unknown count.</summary>
    [Fact]
    public void IsCountUnknown_ShouldBeTrue_OnlyForSequencesWithoutACount()
    {
        Assert.True(SequenceQueryExpressions.IsCountUnknown(Node() with { Sequence = new SequenceState(SequenceStatus.NotTaken, null, More: false) }));
        Assert.True(SequenceQueryExpressions.IsCountUnknown(Node() with { Sequence = new SequenceState(SequenceStatus.Taken, null, More: true) }));
        Assert.False(SequenceQueryExpressions.IsCountUnknown(Node()));
        Assert.False(SequenceQueryExpressions.IsCountUnknown(Node() with { Sequence = null }));
    }

    private static VariableNode Node(string castTypeName = "", params VariableNode[] children) =>
        new("x", "Shop.Lines", "Count = 3", VariableKind.Object, children, ChildCastTypeName: castTypeName, Sequence: Counted);

    private static VariableNode Element(string name, bool needsCast) =>
        new(name, "System.String", "a", VariableKind.String, [], NeedsCast: needsCast);
}
