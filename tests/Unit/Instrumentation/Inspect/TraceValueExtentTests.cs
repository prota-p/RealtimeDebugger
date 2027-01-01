using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using System.Collections;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Inspect;

/// <summary>Copies a value as the Trace Value Extent says (levels of members, number of sequence elements, number of characters).</summary>
public sealed class TraceValueExtentTests
{
    private static readonly TraceValueInspectionService Service = new(new ClrTypeNameResolver());

    private static TraceValueNode Build(object? value, TraceValueExtent extent, out TraceValueExtent used, Type? staticType = null)
        => Service.BuildEvaluationNode("x", TraceValueEvaluation.Ok(value), staticType ?? value?.GetType() ?? typeof(object), extent, out used);

    private static TraceValueNode Build(object? value, int depth = 1, int? elements = null, int chars = TraceValueExtent.DefaultChars, Type? staticType = null)
        => Build(value, new TraceValueExtent(depth, elements, chars), out _, staticType);

    private static string[] Names(TraceValueNode node) => [.. node.Children.Select(child => child.Name)];

    private static string[] Summaries(TraceValueNode node) => [.. node.Children.Select(child => child.Summary)];

    // ==== Default: only sequences that have a count are listed ====

    [Fact]
    [Trait("Spec", "Spec.Extent.ChildrenAreElements")]
    public void List_ShouldListElementsOnly_WhenElementsIsOmitted()
    {
        var node = Build(new List<string> { "a", "b", "c" }, new TraceValueExtent(1, null, 256), out var used);

        // The children are only the elements. Count, Capacity, and _items are not mixed in.
        Assert.Equal(["[0]", "[1]", "[2]"], Names(node));
        Assert.Equal(["a", "b", "c"], Summaries(node));
        Assert.Equal((TraceValueSequenceStatus.Taken, 3L, false), (node.Sequence!.Status, node.Sequence.Count, node.Sequence.More));
        Assert.Equal(TraceValueExtent.InspectDefaultElements, used.Elements);
    }

    [Fact]
    [Trait("Spec", "Spec.Extent.EnumeratesOnlyWhenAsked")]
    public void Iterator_ShouldNotBeEnumerated_WhenElementsIsOmitted()
    {
        var moved = 0;
        var node = Build(Counting(3, () => moved++), new TraceValueExtent(1, null, 256), out var used);

        Assert.Equal(0, moved);
        Assert.Equal((TraceValueSequenceStatus.NotTaken, (long?)null), (node.Sequence!.Status, node.Sequence.Count));
        Assert.Equal(0, used.Elements);
        // When it is not listed, the children are members (fields of the iterator type), not elements.
        Assert.DoesNotContain(node.Children, child => child.Name.StartsWith('['));
    }

    [Fact]
    [Trait("Spec", "Spec.Extent.EnumeratesOnlyWhenAsked")]
    public void Iterator_ShouldBeEnumerated_WhenElementsIsWritten()
    {
        var node = Build(Counting(3, () => { }), depth: 0, elements: 10);

        // There is no index, so the element names are expressions that point by position (x.ElementAt(0)).
        Assert.Equal(["ElementAt(0)", "ElementAt(1)", "ElementAt(2)"], Names(node));
        // It was copied to the end, so the counted number is the total count.
        Assert.Equal((TraceValueSequenceStatus.Taken, 3L, false), (node.Sequence!.Status, node.Sequence.Count, node.Sequence.More));
    }

    [Fact]
    public void Iterator_ShouldStepOnlyOnceBeyondTheLimit_AndSayMore()
    {
        var moved = 0;
        var node = Build(Counting(1_000_000, () => moved++), depth: 0, elements: 2);

        Assert.Equal(["ElementAt(0)", "ElementAt(1)"], Names(node));
        Assert.Equal((TraceValueSequenceStatus.Taken, (long?)null, true), (node.Sequence!.Status, node.Sequence.Count, node.Sequence.More));
        // Copies 2 elements and advances only one more step to see "is there more".
        Assert.Equal(3, moved);
    }

    [Fact]
    public void List_ShouldSayMoreFromCount_WithoutReadingBeyondTheLimit()
    {
        var node = Build(Enumerable.Range(0, 50).ToList(), depth: 0, elements: 2);

        Assert.Equal(["0", "1"], Summaries(node));
        Assert.Equal((50L, true), (node.Sequence!.Count, node.Sequence.More));
    }

    [Fact]
    public void ElementsZero_ShouldReturnMembers_AndMarkTheSequenceAsNotTaken()
    {
        var node = Build(new List<int> { 1, 2 }, depth: 1, elements: 0);

        Assert.Contains("Count", Names(node));
        Assert.DoesNotContain("[0]", Names(node));
        Assert.Equal((TraceValueSequenceStatus.NotTaken, 2L), (node.Sequence!.Status, node.Sequence.Count));
    }

    // ==== depth is counted from the elements ====

    [Fact]
    public void Depth_ShouldCountFromEachElement_WhenElementsAreTaken()
    {
        var list = new List<Pair> { new("k1", 1), new("k2", 2) };

        var flat = Build(list, depth: 0, elements: 10);
        var withMembers = Build(list, depth: 1, elements: 10);

        Assert.All(flat.Children, child => Assert.Empty(child.Children));
        Assert.All(withMembers.Children, child => Assert.Equal(["Key", "Value"], Names(child)));
    }

    [Fact]
    public void Depth_ShouldExpandMembersLevelByLevel_ForNonSequence()
    {
        var target = new Outer(new Inner(new Pair("k", 1)));

        Assert.Empty(Build(target, depth: 0).Children);
        var one = Build(target, depth: 1);
        Assert.Equal(["Inner"], Names(one));
        Assert.Empty(one.Children[0].Children);
        var three = Build(target, depth: 3);
        Assert.Equal(["Key", "Value"], Names(three.Children[0].Children[0]));
    }

    [Fact]
    public void NestedSequenceMember_ShouldNotBeEnumerated_ButCarryItsCount()
    {
        var node = Build(new Holder([1, 2, 3], Counting(5, () => { })), depth: 2);

        var items = node.Children.Single(child => child.Name == "Items");
        var lazy = node.Children.Single(child => child.Name == "Lazy");
        // A sequence at a level on the way is not enumerated. Only the mark that it is a sequence, and the count if it can be read. The children are members.
        Assert.Equal((TraceValueSequenceStatus.NotTaken, 3L), (items.Sequence!.Status, items.Sequence.Count));
        Assert.Equal("int[3]", items.Summary);
        Assert.Equal((TraceValueSequenceStatus.NotTaken, (long?)null), (lazy.Sequence!.Status, lazy.Sequence.Count));
        Assert.DoesNotContain(items.Children, child => child.Name.StartsWith('['));
    }

    // ==== Kinds of sequences ====

    [Fact]
    public void Dictionary_ShouldNameElementsByKeyLiteral_AndCarryTheValue()
    {
        var node = Build(new Dictionary<string, int> { ["role"] = 1, ["name"] = 2 }, depth: 0, elements: 10);

        Assert.Equal(["[\"role\"]", "[\"name\"]"], Names(node));
        Assert.Equal(["1", "2"], Summaries(node));
    }

    [Fact]
    public void Dictionary_ShouldFallBackToPositionAndPair_WhenKeyCannotBeWritten()
    {
        var dictionary = new Dictionary<object, int> { [new Pair("k", 1)] = 10, ["quo\"te"] = 20, [-1] = 30, [7] = 40 };

        var node = Build(dictionary, depth: 1, elements: 10);

        // Composite keys, strings that need escaping, and negative numbers are not written in the expression. The name is an expression that points by position, and the element is a key-value pair.
        Assert.Equal(["ElementAt(0)", "ElementAt(1)", "ElementAt(2)", "[7]"], Names(node));
        Assert.Equal(["Key", "Value"], Names(node.Children[0]).Where(name => name is "Key" or "Value"));
        Assert.Equal("40", node.Children[3].Summary);
    }

    [Fact]
    public void HashSet_ShouldNameElementsByPosition()
    {
        var node = Build(new HashSet<int> { 5, 6 }, depth: 0);

        Assert.Equal(["ElementAt(0)", "ElementAt(1)"], Names(node));
        Assert.Equal(["5", "6"], Summaries(node));
        Assert.Equal(2L, node.Sequence!.Count);
        Assert.All(node.Children, child => Assert.False(child.NeedsCast));
    }

    [Fact]
    public void MultiDimensionalArray_ShouldNameElementsByIndexTuple()
    {
        var node = Build(new int[2, 2] { { 1, 2 }, { 3, 4 } }, depth: 0);

        Assert.Equal(["[0, 0]", "[0, 1]", "[1, 0]", "[1, 1]"], Names(node));
        Assert.Equal(["1", "2", "3", "4"], Summaries(node));
        Assert.Equal(4L, node.Sequence!.Count);
    }

    [Fact]
    public void String_ShouldNotBeTreatedAsSequence()
    {
        var node = Build("abc", depth: 1, elements: 10);

        Assert.Null(node.Sequence);
        Assert.Empty(node.Children);
    }

    [Fact]
    public void Elements_ShouldNeedCast_WhenStaticTypeCannotIndex()
    {
        // With the static type IEnumerable<int>, x[0] cannot be bound. It is marked to be built by casting the parent to the actual type.
        var node = Build(new List<int> { 1 }, depth: 0, elements: 10, staticType: typeof(IEnumerable<int>));

        Assert.True(node.Children[0].NeedsCast);
        Assert.Equal("System.Collections.Generic.List<int>", node.ChildCastTypeName);

        var sameShape = Build(new List<int> { 1 }, depth: 0, elements: 10, staticType: typeof(IList<int>));
        Assert.False(sameShape.Children[0].NeedsCast);
    }

    // ==== Truncation is reported in a field ====

    [Fact]
    [Trait("Spec", "Spec.Extent.CutIsSaidInFields")]
    public void Enumeration_ShouldKeepTakenElements_AndSayThrew_WhenMoveNextThrows()
    {
        var node = Build(ThrowingAfter(2), depth: 0, elements: 10);

        Assert.Equal(["ElementAt(0)", "ElementAt(1)"], Names(node));
        Assert.Equal(TraceValueSequenceStatus.Threw, node.Sequence!.Status);
        Assert.Equal("InvalidOperationException after 2 elements", node.Sequence.Detail);
    }

    [Fact]
    [Trait("Spec", "Spec.Extent.CutIsSaidInFields")]
    public void Chars_ShouldCutTheRootOnly_AndCarryTheOriginalLength()
    {
        var text = new string('a', 1000);

        var cut = Build(new Pair(text, 1), depth: 1, elements: null, chars: 300);
        var root = Build(text, depth: 0, elements: null, chars: 300);
        var byDefault = Build(text, depth: 0);
        var whole = Build(text, depth: 0, elements: null, chars: 2000);

        Assert.Equal((301, 1000), (root.Summary.Length, root.OriginalLength));
        Assert.Equal((257, 1000), (byDefault.Summary.Length, byDefault.OriginalLength));
        Assert.Equal((1000, (int?)null), (whole.Summary.Length, whole.OriginalLength));
        // A child's summary is always 256 characters (+ a trailing …), and it does not hold the original length.
        var key = cut.Children.Single(child => child.Name == "Key");
        Assert.Equal((257, (int?)null), (key.Summary.Length, key.OriginalLength));
    }

    [Fact]
    [Trait("Spec", "Spec.Extent.CutIsSaidInFields")]
    public void NodeLimit_ShouldFillNearestLevelFirst_AndMarkWhereItStopped()
    {
        // 600 elements × 2 members = 1,800 nodes exceeds the limit (999 excluding the root). All elements are copied first, and members as far as they fit.
        var list = Enumerable.Range(0, 600).Select(i => new Pair("k" + i, i)).ToList();

        var node = Build(list, depth: 1, elements: 1000);

        Assert.Equal(600, node.Children.Count);
        Assert.False(node.IsNodeLimited);
        Assert.Equal(2, node.Children[0].Children.Count);
        Assert.False(node.Children[0].IsNodeLimited);
        var last = node.Children[599];
        Assert.Empty(last.Children);
        Assert.True(last.IsNodeLimited);
        Assert.Equal(999, CountDescendants(node));
    }

    [Fact]
    public void NodeLimit_ShouldCutElements_WhenElementsAloneExceedIt()
    {
        var node = Build(Enumerable.Range(0, 5000).ToArray(), depth: 0, elements: 1000);

        Assert.Equal(999, node.Children.Count);
        Assert.True(node.IsNodeLimited);
        Assert.True(node.Sequence!.More);
    }

    // ==== Summary: a sequence that has a count says the count ====

    [Theory]
    [MemberData(nameof(CountSummaries))]
    public void Summary_ShouldSayTheCount_ForSequencesWithoutOwnToString(object value, string expected)
        => Assert.Equal(expected, TraceValueNode.From("x", value).Summary);

    public static TheoryData<object, string> CountSummaries => new()
    {
        { new List<int> { 1, 2, 3 }, "Count = 3" },
        { new Dictionary<string, int>(), "Count = 0" },
        { new HashSet<string> { "a" }, "Count = 1" },
        { new Queue<int>([1, 2]), "Count = 2" },
        { new ReadOnlyOnly(4), "Count = 4" },
        { new int[5], "int[5]" },
        { new string[2, 3], "string[2, 3]" },
        { new int[3][], "int[3][]" },
        { new Pair[1], "Pair[1]" },
    };

    [Fact]
    public void Summary_ShouldKeepToString_WhenTheSequenceDefinesIt()
        => Assert.Equal("custom", TraceValueNode.From("x", new ListWithToString()).Summary);

    [Fact]
    public void Summary_ShouldKeepTheTypeName_WhenSequenceHasNoCount_OrCountThrows()
    {
        Assert.DoesNotContain("Count =", TraceValueNode.From("x", Counting(3, () => { })).Summary);
        Assert.DoesNotContain("Count =", TraceValueNode.From("x", new ThrowingCount()).Summary);
    }

    [Fact]
    public void Node_ShouldStayAt48Bytes_AndHitValuesShouldNotCarryTheLength()
    {
        // The values of a hit are allocated as an array for each hit. The sequence status and the original length are placed behind one reference, so the struct does not grow.
        Assert.Equal(48, System.Runtime.CompilerServices.Unsafe.SizeOf<TraceValueNode>());

        var hitValue = TraceValueNode.From("s", new string('a', 1000));
        Assert.Equal((257, (int?)null), (hitValue.Summary.Length, hitValue.OriginalLength));
        var watched = TraceValueNode.FromEvaluation("s", TraceValueEvaluation.Ok(new string('a', 1000)));
        Assert.Null(watched.OriginalLength);
    }

    private static int CountDescendants(TraceValueNode node)
        => node.Children.Sum(child => 1 + CountDescendants(child));

    private static IEnumerable<int> Counting(int count, Action onMove)
    {
        for (var i = 0; i < count; i++)
        {
            onMove();
            yield return i;
        }
    }

    private static IEnumerable<int> ThrowingAfter(int count)
    {
        for (var i = 0; i < count; i++)
        {
            yield return i;
        }

        throw new InvalidOperationException("collection was modified");
    }

    // Not a record (EqualityContract would be listed among the members and make the node count hard to read).
    private sealed class Pair(string key, int value)
    {
        public string Key { get; } = key;

        public int Value { get; } = value;
    }

    private sealed class Outer(Inner inner)
    {
        public Inner Inner { get; } = inner;
    }

    private sealed class Inner(Pair pair)
    {
        public Pair Pair { get; } = pair;
    }

    private sealed class Holder(int[] items, IEnumerable<int> lazy)
    {
        public int[] Items { get; } = items;

        public IEnumerable<int> Lazy { get; } = lazy;
    }

    private sealed class ReadOnlyOnly(int count) : IReadOnlyCollection<int>
    {
        public int Count { get; } = count;

        public IEnumerator<int> GetEnumerator() => Enumerable.Range(0, Count).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ListWithToString : List<int>
    {
        public override string ToString() => "custom";
    }

    private sealed class ThrowingCount : IReadOnlyCollection<int>
    {
        public int Count => throw new InvalidOperationException();

        public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
