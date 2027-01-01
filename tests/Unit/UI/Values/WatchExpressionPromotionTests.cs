using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>Duplicate check of "add to Watch": does not request if the row of the destination set already records the same expression.</summary>
/// <remarks>The add operation itself (creates the row if there is none, turns on a row that is off) belongs to <see cref="RowEditsTests"/>.</remarks>
public sealed class WatchExpressionPromotionTests
{
    private const string Key = "src/App";

    /// <summary>Duplicate if the same expression is already recorded in the target row (a difference in case is a different expression).</summary>
    [Fact]
    public void IsDuplicate_ShouldBeTrue_WhenTheRowAlreadyRecordsTheExpression()
    {
        var row = Row(Key, 4, "count", "order.Total");

        Assert.True(WatchExpressionPromotion.IsDuplicate("order.Total", row));
        Assert.False(WatchExpressionPromotion.IsDuplicate("Order.Total", row));
        Assert.False(WatchExpressionPromotion.IsDuplicate("elsewhere.Total", row));
    }

    /// <summary>An expression composed in the forms the instrumentation sends in the value tree (variables, members, literal indexes, casts) may be saved.</summary>
    [Theory]
    [InlineData("count")]
    [InlineData("this")]
    [InlineData("order.Customer.Name")]
    [InlineData("items[0]")]
    [InlineData("grid[1, 2]")]
    [InlineData("map[\"key with space\"].Value")]
    [InlineData("map['c']")]
    [InlineData("flags[true]")]
    [InlineData("ids[42L]")]
    [InlineData("ids[7ul]")]
    [InlineData("((Game.Laser)w).Heat")]
    [InlineData("((System.Collections.Generic.Dictionary<string, int[]>)x)[\"a\"]")]
    [InlineData("((\"Game.Laser, Assembly-CSharp\")w).Heat")]
    [InlineData("((Game.Core)((Game.Laser)w).Core).Temp")]
    [InlineData("_field.@class")]
    [InlineData("seen.ElementAt(2)")]
    [InlineData("map.ElementAt(3).Value")]
    [InlineData("table.Cast<object>().ElementAt(0)")]
    [InlineData("((System.Collections.Generic.IEnumerable<int>)x).ElementAt(12).Name")]
    public void CanSave_ShouldAcceptTraversals(string expression)
    {
        Assert.True(WatchExpressionPromotion.CanSave(expression, null));
    }

    /// <summary>An expression whose names contain calls, operators, `new`, or spaces (forms a fake debuggee can claim) is not saved from a value row.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("order.Delete()")]
    [InlineData("seen.ElementAt(Evil())")]
    [InlineData("seen.ElementAt(-1)")]
    [InlineData("seen.ElementAt()")]
    [InlineData("seen.ElementAt(1, 2)")]
    [InlineData("seen.ElementAtOrDefault(1)")]
    [InlineData("seen.Cast<object>()")]
    [InlineData("seen.Cast<Evil>().ElementAt(0)")]
    [InlineData("seen.Cast<object>().First()")]
    [InlineData("ElementAt(0)")]
    [InlineData("System.Diagnostics.Process.Start(\"calc\")")]
    [InlineData("x + System.IO.File.ReadAllText(\"a\").Length")]
    [InlineData("order.Name + System.IO.File.ReadAllText(\"a\")")]
    [InlineData("items[Evil()]")]
    [InlineData("items[0].Clear()")]
    [InlineData("items[new K(1)]")]
    [InlineData("items[-1]")]
    [InlineData("map[\"a\\\"b\"]")]
    [InlineData("((Game.Laser)w.Fire()).Heat")]
    [InlineData("((Evil())w).Heat")]
    [InlineData("((\"T\" + Evil())w).Heat")]
    [InlineData("a ?? b")]
    [InlineData("a.b ")]
    [InlineData("a\n.b")]
    [InlineData("a..b")]
    [InlineData("a.")]
    [InlineData("1a")]
    [InlineData("(a)")]
    [InlineData("a = 1")]
    [Trait("Threat", "fake-debuggee")]
    public void CanSave_ShouldRejectAnythingElse(string expression)
    {
        Assert.False(WatchExpressionPromotion.CanSave(expression, null));
        Assert.False(WatchExpressionPromotion.CanSave(expression, Row(Key, 4, "count")));
    }

    /// <summary>An expression traversed from an expression already in the row (written by a human or AI) as the root may be saved. One with a call added beyond the root is not saved.</summary>
    [Fact]
    public void CanSave_ShouldAcceptTraversalFromAnExpressionAlreadyInTheRow()
    {
        var row = Row(Key, 4, "this.GetOrders()", "a.Count > 100");

        Assert.True(WatchExpressionPromotion.CanSave("this.GetOrders()", row));
        Assert.True(WatchExpressionPromotion.CanSave("this.GetOrders()[0].Name", row));
        Assert.True(WatchExpressionPromotion.CanSave("((Game.Order)this.GetOrders()[0]).Total", row));
        Assert.False(WatchExpressionPromotion.CanSave("this.GetOrders()[0].Delete()", row));
        Assert.False(WatchExpressionPromotion.CanSave("this.GetOrders().Clear()", row));
        Assert.False(WatchExpressionPromotion.CanSave("Evil(this.GetOrders())", row));
        Assert.False(WatchExpressionPromotion.CanSave("this.GetOther()", row));
        Assert.False(WatchExpressionPromotion.CanSave("this.GetOrders()[0].Name", null));
    }

    /// <summary>A form is accepted as traversed from a row expression only when the row expression is at the root position (even if a member name happens to equal the row expression, it is not regarded as the root).</summary>
    [Fact]
    [Trait("Threat", "fake-debuggee")]
    public void CanSave_ShouldTreatARowExpressionAsTheRoot_OnlyAtTheRootPosition()
    {
        var row = Row(Key, 4, "a.Count > 100", "this.GetOrders()");

        Assert.True(WatchExpressionPromotion.CanSave("((Game.Orders)this.GetOrders()).Total", row));
        Assert.False(WatchExpressionPromotion.CanSave("Evil().this.GetOrders()", row));
        Assert.False(WatchExpressionPromotion.CanSave("x[this.GetOrders()]", row));
        Assert.False(WatchExpressionPromotion.CanSave("((this.GetOrders())x).Name", row));
    }

    /// <summary>Does not crash on a deeply nested expression (rejects at the limit).</summary>
    [Fact]
    [Trait("Threat", "fake-debuggee")]
    public void CanSave_ShouldRejectDeeplyNestedCasts_WithoutOverflowingTheStack()
    {
        var deep = string.Concat(Enumerable.Repeat("((T)", 100_000)) + "x" + new string(')', 100_000);
        var deepType = "((" + string.Concat(Enumerable.Repeat("A<", 100_000)) + "B" + new string('>', 100_000) + ")x)";

        Assert.False(WatchExpressionPromotion.CanSave(deep, null));
        Assert.False(WatchExpressionPromotion.CanSave(deepType, null));
    }

    /// <summary>No row, or a row that is off (the expression is not recorded), is not a duplicate (adding turns it back on).</summary>
    [Fact]
    public void IsDuplicate_ShouldBeFalse_WhenTheRowIsMissingOrSwitchedOff()
    {
        Assert.False(WatchExpressionPromotion.IsDuplicate("order.Total", null));
        Assert.False(WatchExpressionPromotion.IsDuplicate("order.Total", Row(Key, 4, "order.Total") with { Trace = TraceIntent.Of("order.Total") with { Enabled = false } }));
    }
}
