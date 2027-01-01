using System.Globalization;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Projections;

/// <summary>The value text in one row of a list (hit rows of Trace Log, node headings, the right of Code lines): shortens the recorded tree.</summary>
public sealed class CompactValueTextTests
{
    /// <summary>A value whose inside was not recorded has the same text as before (a summary that is only a type name becomes the short type name; the summary of a sequence stays as is too).</summary>
    [Fact]
    public void Of_ShouldKeepTheSummary_WhenNothingInsideWasRecorded()
    {
        Assert.Equal("21", CompactValueText.Of(Value("LastResult", "21")));
        Assert.Equal("Count = 9", CompactValueText.Of(new VariableNode("History", "List`1", "Count = 9", VariableKind.Object, [], Sequence: new SequenceState(SequenceStatus.NotTaken, 9, More: false))));
        Assert.Equal("Item", CompactValueText.Of(new VariableNode("item", "Shop.Item", "Shop.Item", VariableKind.Object, [])));
    }

    /// <summary>A sequence is `(count) [element, …]`. Elements that could not all be recorded are `…`, and a sequence with an unknown count is written without the count.</summary>
    [Fact]
    public void Of_ShouldWriteSequences_WithTheCountAndTheRecordedElements()
    {
        Assert.Equal("(2,340) [0, 1, 2, …]", CompactValueText.Of(Sequence(2340, more: true, Elements(3))));
        Assert.Equal("(2) [0, 1]", CompactValueText.Of(Sequence(2, more: false, Elements(2))));
        Assert.Equal("[0, 1, …]", CompactValueText.Of(Sequence(null, more: true, Elements(2))));
        Assert.Equal("(5)", CompactValueText.Of(Sequence(5, more: true, [])));
    }

    /// <summary>Members are `{name=value, …}` (public ones only). One level below the root shows its contents; below that, the summary (the count for a sequence).</summary>
    [Fact]
    public void Of_ShouldWriteMembers_AndOpenOnlyOneLevelBelowTheRoot()
    {
        var history = Sequence(9, more: true, Elements(2)) with { Name = "History" };
        var deep = new VariableNode("Owner", "Shop.Customer", "Shop.Customer", VariableKind.Object, [Value("Name", "Ann")]);
        var self = new VariableNode("this", "Calc", "Calc", VariableKind.Object,
            [Value("LastResult", "21"), history, deep, Value("_secret", "x") with { IsNonPublic = true }]);
        var orders = Sequence(2, more: false, [Object("[0]", Value("Id", "1"), Value("Total", "300")), Object("[1]", Value("Id", "2"), Value("Total", "120"))]);

        Assert.Equal("{LastResult=21, History=(9) [0, 1, …], Owner={Name=Ann}}", CompactValueText.Of(self));
        Assert.Equal("(2) [{Id=1, Total=300}, {Id=2, Total=120}]", CompactValueText.Of(orders));

        // Below the second level, summaries: only the count for a sequence, the summary for an object.
        var nested = Sequence(1, more: false, [Object("[0]", history, deep)]);
        Assert.Equal("(1) [{History=(9), Owner=Customer}]", CompactValueText.Of(nested));
    }

    /// <summary>On reaching the limit of characters, stops traversing and ends with `…` (regardless of the size of the recorded tree).</summary>
    [Fact]
    public void Of_ShouldStopAtTheLimit()
    {
        var big = Sequence(1000, more: false, Elements(1000));

        var text = CompactValueText.Of(big, maxChars: 20);

        Assert.Equal("(1,000) [0, 1, 2, 3,…", text);
        Assert.Equal(CompactValueText.MaxChars + 1, CompactValueText.Of(big).Length);
        Assert.EndsWith("…", CompactValueText.Of(big));
    }

    private static VariableNode Value(string name, string summary) => new(name, "System.String", summary, VariableKind.Primitive, []);

    private static VariableNode Object(string name, params VariableNode[] members) => new(name, "Shop.Order", "Shop.Order", VariableKind.Object, members);

    private static VariableNode[] Elements(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new VariableNode($"[{i}]", "System.Int32", i.ToString(CultureInfo.InvariantCulture), VariableKind.Primitive, []))];

    private static VariableNode Sequence(long? count, bool more, VariableNode[] elements) =>
        new("samples", "List`1", "Count = " + count, VariableKind.Object, elements, Sequence: new SequenceState(SequenceStatus.Taken, count, more));
}
