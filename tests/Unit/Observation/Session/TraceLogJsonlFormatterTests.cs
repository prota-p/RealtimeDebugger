using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>The hit line of the trace-log: writing a value tree and reading it back restores the original (the premise that a Recording can fully restore value trees).</summary>
public sealed class TraceLogJsonlFormatterTests
{
    /// <summary>The hit line writes Locals (`locals`) and the evaluation results of Watch Expressions (`watchExpressions`) in separate fields, and their origin does not change when read back. A hit without expressions has no `watchExpressions` field.</summary>
    [Fact]
    public void FormatHit_ShouldKeepWatchExpressionsApartFromVariables_AndRoundTrip()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Order.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var order = new VariableNode("order", "Order", "{Order}", VariableKind.Object, []);
        // Even if the expression is the variable name itself, they are not mixed up because the fields differ.
        var watched = new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Total", "System.Decimal", "9.5", VariableKind.Primitive, [])]);
        var total = new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, []);

        var withExpressions = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, [order]) { WatchExpressions = [watched, total] });
        var withoutExpressions = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, [order]));

        var json = Assert.Single(JsonLines.Parse(withExpressions));
        Assert.Equal(["order"], json.GetProperty("locals").EnumerateArray().Select(value => value.GetProperty("name").GetString()));
        Assert.Equal(["order", "order.Total"], json.GetProperty("watchExpressions").EnumerateArray().Select(value => value.GetProperty("name").GetString()));
        Assert.False(Assert.Single(JsonLines.Parse(withoutExpressions)).TryGetProperty("watchExpressions", out _));

        var restored = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(withExpressions)).ToHitEntry(Guid.Empty);
        Assert.Equal(["order"], restored.Locals.Select(value => value.Name));
        Assert.Equal(["order", "order.Total"], restored.WatchExpressions.Select(value => value.Name));
        Assert.Single(restored.WatchExpressions[0].Children);
        Assert.Empty(Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(withoutExpressions)).WatchExpressions);
    }

    /// <summary>A hit that passed with the setting not to take Locals writes an empty `locals` and `localsNotRecorded: true`, and the mark remains when read back. A hit that took them has no mark field.</summary>
    [Fact]
    public void HitLine_ShouldRoundTripLocalsNotRecorded_AndOmitItWhenLocalsWereRecorded()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Order.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var total = new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, []);

        var notRecorded = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, []) { WatchExpressions = [total], LocalsNotRecorded = true });
        var recorded = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, [total]));

        var json = Assert.Single(JsonLines.Parse(notRecorded));
        Assert.Empty(json.GetProperty("locals").EnumerateArray());
        Assert.True(json.GetProperty("localsNotRecorded").GetBoolean());
        Assert.False(Assert.Single(JsonLines.Parse(recorded)).TryGetProperty("localsNotRecorded", out _));

        var restored = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(notRecorded)).ToHitEntry(Guid.Empty);
        Assert.True(restored.LocalsNotRecorded);
        Assert.Equal(["order.Total"], restored.WatchExpressions.Select(value => value.Name));
        Assert.False(Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(recorded)).ToHitEntry(Guid.Empty).LocalsNotRecorded);
    }

    /// <summary>The values of an expression with an extent (elements, sequence state, the original length of a cut string, the node limit mark) lose nothing when written and read back. A node without them does not write the fields.</summary>
    [Fact]
    public void HitLine_ShouldRoundTripTheCopiedTree_OfAWatchExpressionWithAnExtent()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Order.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var lines = new VariableNode(
            "order.Lines", "System.Collections.Generic.List<Line>", "Count = 3", VariableKind.Object,
            [
                new VariableNode("[0]", "Line", "{Line}", VariableKind.Object, [new VariableNode("Sku", "System.String", "\"A\"", VariableKind.String, [])]),
                new VariableNode("[1]", "Line", "{Line}", VariableKind.Object, [], IsNodeLimited: true),
            ],
            Sequence: new SequenceState(SequenceStatus.Taken, 3, More: true));
        var failing = new VariableNode("order.Failing", "Iterator", "{Iterator}", VariableKind.Object, [], Sequence: new SequenceState(SequenceStatus.Threw, null, More: false, "InvalidOperationException after 1 elements"));
        var note = new VariableNode("order.Note", "System.String", "\"xxx\"", VariableKind.String, [], OriginalLength: 4812);
        var plain = new VariableNode("order.Id", "System.Int32", "7", VariableKind.Primitive, []);

        var line = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, []) { WatchExpressions = [lines, failing, note, plain] });

        var written = Assert.Single(JsonLines.Parse(line)).GetProperty("watchExpressions");
        Assert.Equal("""{"status":"taken","count":3,"more":true}""", written[0].GetProperty("sequence").GetRawText());
        Assert.True(written[0].GetProperty("children")[1].GetProperty("nodeLimited").GetBoolean());
        Assert.Equal(4812, written[2].GetProperty("originalLength").GetInt32());
        Assert.Equal(["name", "type", "kind", "summary"], written[3].EnumerateObject().Select(property => property.Name));

        var restored = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(line)).ToHitEntry(Guid.Empty).WatchExpressions;
        Assert.Equal((lines.Sequence, failing.Sequence, note.OriginalLength), (restored[0].Sequence, restored[1].Sequence, restored[2].OriginalLength));
        Assert.Equal([false, true], restored[0].Children.Select(child => child.IsNodeLimited));
        Assert.Equal("Sku", Assert.Single(restored[0].Children[0].Children).Name);
    }

    /// <summary>
    /// For a hit whose expression is a Locals variable itself, the file has the value in both fields (people and AI reading it do not look up numbers).
    /// When read back, only the elements whose contents are all the same are merged into the same instance as in Locals (no duplicates are held).
    /// </summary>
    [Fact]
    public void HitLine_ShouldWriteLocalWatchExpressionAsValue_AndShareTheLocalWhenReadBack()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Order.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var count = new VariableNode("count", "System.Int32", "1", VariableKind.Primitive, []);
        var order = new VariableNode("order", "Order", "{Order}", VariableKind.Object, []);
        // A value with the same name but a different summary (different contents) is not merged.
        var otherCount = count with { Summary = "2" };

        var line = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, [count, order]) { WatchExpressions = [order, otherCount] });

        var written = Assert.Single(JsonLines.Parse(line)).GetProperty("watchExpressions");
        Assert.Equal(
            [("order", "{Order}"), ("count", "2")],
            written.EnumerateArray().Select(value => (value.GetProperty("name").GetString()!, value.GetProperty("summary").GetString()!)));

        var restored = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(line)).ToHitEntry(Guid.Empty);
        Assert.Same(restored.Locals[1], restored.WatchExpressions[0]);
        Assert.NotSame(restored.Locals[0], restored.WatchExpressions[1]);
        Assert.Equal(otherCount, restored.WatchExpressions[1]);
    }

    [Fact]
    public void HitLine_ShouldRoundTripNonPublicFlag_AndOmitItForPublicNodes()
    {
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Home.razor")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var home = new VariableNode("this", "Home", "{Home}", VariableKind.Object,
        [
            new VariableNode("Title", "System.String", "Home", VariableKind.String, []),
            new VariableNode("_count", "System.Int32", "42", VariableKind.Primitive, [], IsNonPublic: true),
        ]);

        var line = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, [home]));

        // The default (public) is omitted, and nonPublic: true is written only when it is non-public.
        var children = Assert.Single(JsonLines.Parse(line)).GetProperty("locals")[0].GetProperty("children");
        Assert.False(children[0].TryGetProperty("nonPublic", out _));
        Assert.True(children[1].GetProperty("nonPublic").GetBoolean());

        var parsed = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(line));
        var restored = Assert.Single(parsed.Locals);
        Assert.Equal([false, true], restored.Children.Select(child => child.IsNonPublic));
    }

    [Fact]
    public void HitLine_ShouldRoundTripCastMarks_AndOmitThemWhenNoCastIsNeeded()
    {
        // The type name of the parent and the marks of the children are written and read back, so that a Recording can also insert casts into the expressions of expanded children.
        var map = InstrumentationMapFactory.Map(
            files: [InstrumentationMapFactory.File("Weapon.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4)]);
        var weapon = new VariableNode("w", "Game.Laser", "Game.Laser", VariableKind.Object,
        [
            new VariableNode("Damage", "System.Int32", "7", VariableKind.Primitive, []),
            new VariableNode("Heat", "System.Single", "1.5", VariableKind.Primitive, [], NeedsCast: true),
        ],
        ChildCastTypeName: "Game.Laser");

        var line = TraceLogJsonlFormatter.FormatHit(map, 5, new TraceHitEntry(Guid.Empty, 0, 1, DateTimeOffset.UnixEpoch, [weapon]));

        var value = Assert.Single(JsonLines.Parse(line)).GetProperty("locals")[0];
        Assert.Equal("Game.Laser", value.GetProperty("childCastType").GetString());
        Assert.False(value.GetProperty("children")[0].TryGetProperty("needsCast", out _));
        Assert.True(value.GetProperty("children")[1].GetProperty("needsCast").GetBoolean());
        Assert.False(value.GetProperty("children")[0].TryGetProperty("childCastType", out _));

        var parsed = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(line));
        var restored = Assert.Single(parsed.Locals);
        Assert.Equal("Game.Laser", restored.ChildCastTypeName);
        Assert.Equal([false, true], restored.Children.Select(child => child.NeedsCast));
    }

    /// <summary>The line saying the current set switched can be read back. A line with a missing field and a line without an id are broken lines. The first line of a chunk has no currentSet field while the set is not known yet.</summary>
    [Fact]
    public void CurrentSetLine_ShouldRoundTrip_AndTheChunkMetaShouldOmitAnUnknownSet()
    {
        var at = DateTimeOffset.UnixEpoch.AddSeconds(3);
        var line = TraceLogJsonlFormatter.FormatCurrentSet(7, at, new ObservationSetRef("checkout", "Checkout"));

        var parsed = Assert.IsType<TraceLogJsonlFormatter.TraceLogCurrentSetLine>(TraceLogJsonlFormatter.TryParseLine(line));
        Assert.Equal((7ul, at, new ObservationSetRef("checkout", "Checkout")), (parsed.Tick, parsed.At, parsed.CurrentSet));
        Assert.IsType<TraceLogJsonlFormatter.TraceLogBrokenLine>(TraceLogJsonlFormatter.TryParseLine("""{"type":"currentSet","tick":7,"at":"1970-01-01T00:00:03+00:00","setId":"checkout"}"""));
        Assert.IsType<TraceLogJsonlFormatter.TraceLogBrokenLine>(TraceLogJsonlFormatter.TryParseLine("""{"type":"currentSet","tick":7,"at":"1970-01-01T00:00:03+00:00","setId":"","name":"x"}"""));

        var unknown = TraceLogJsonlFormatter.FormatChunkMeta("src/P0", Guid.Empty, Guid.Empty, 1, 0, 599, at);
        var known = TraceLogJsonlFormatter.FormatChunkMeta("src/P0", Guid.Empty, Guid.Empty, 1, 0, 599, at, new ObservationSetRef("checkout", "Checkout"));
        Assert.False(Assert.Single(JsonLines.Parse(unknown)).TryGetProperty("currentSet", out _));
        Assert.Equal("Checkout", Assert.Single(JsonLines.Parse(known)).GetProperty("currentSet").GetProperty("name").GetString());
    }
}
