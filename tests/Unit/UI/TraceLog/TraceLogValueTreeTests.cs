using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>The value tree of an expanded hit: rows that open one level at a time, and the status row of a recorded sequence (the same order of children as in Values).</summary>
public sealed class TraceLogValueTreeTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly HashSet<TraceLogHitKey> NothingExpanded = [];

    /// <summary>
    /// The value tree of an expanded hit is flattened into equal-height rows directly under the hit (virtualization can handle only equal-height rows).
    /// Expanding a hit shows only the first level, and children are listed only under an opened value (opens one level at a time).
    /// </summary>
    [Fact]
    public void RowAt_ShouldFlattenOpenedVariables_OneLevelAtATime()
    {
        var project = Project(BuildId);
        var payload = new VariableNode("payload", "Order", "{Order}", VariableKind.Object, [new VariableNode("Id", "System.Int32", "42", VariableKind.Primitive, [])]);
        var count = new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, []);
        var sources = Sources(project, Record(100, [new TraceHitEntry(BuildId, 0, 7, At(100), [payload, count]), Hit(1)]));
        var key = new TraceLogHitKey(BuildId, 100, TraceEventNumbering.SeqOf(100, 0));

        var collapsed = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, previous: null);
        Assert.Equal(2, collapsed.RowCount);

        var expanded = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, new HashSet<TraceLogHitKey> { key }, collapsed);
        Assert.Equal(5, expanded.RowCount);
        var firstLevel = Rows(expanded);
        Assert.True(firstLevel[0].Hit!.IsExpanded);
        Assert.Equal(2, firstLevel[1].Variable!.LocalsCount);
        Assert.Equal([("payload", 1, true, false), ("count", 1, false, false)], firstLevel.Skip(2).Take(2).Select(row => (row.Variable!.Node.Name, row.Variable.Depth, row.Variable.CanExpand, row.Variable.IsExpanded)));

        var opened = TraceLogProjection.BuildIndex(
            sources, TraceLogFilter.None, new HashSet<TraceLogHitKey> { key }, expanded, openedValues: new HashSet<TraceLogValueKey> { new(key, "0") });
        Assert.Equal(6, opened.RowCount);
        var rows = Rows(opened);
        Assert.Equal([TraceLogRowKind.Variable, TraceLogRowKind.Variable, TraceLogRowKind.Variable, TraceLogRowKind.Variable, TraceLogRowKind.Hit], rows.Skip(1).Select(row => row.Kind));
        Assert.Equal([("payload", 1), ("Id", 2), ("count", 1)], rows.Skip(2).Take(3).Select(row => (row.Variable!.Node.Name, row.Variable.Depth)));
        Assert.True(rows[2].Variable!.IsExpanded);
    }

    /// <summary>
    /// The rows of an expanded hit: expressions → the Locals group row → Locals one level deeper, while the group is open. The group starts closed if the hit has expressions, and open if it has none.
    /// The number of rows and the row at each position agree, and there is no row after the last. Values keep their keys whether the group is open or closed.
    /// </summary>
    /// <param name="opened">The opened values, by path (`locals` = the group was toggled), separated by spaces.</param>
    /// <param name="expected">The rows as `depth:path`.</param>
    [Theory]
    [InlineData(true, 2, false, "", "0:0 0:locals-")]
    [InlineData(true, 2, false, "locals", "0:0 0:locals+ 1:1 1:2")]
    [InlineData(true, 2, false, "0 locals 1", "0:0 1:0.0 0:locals+ 1:1 2:1.0 1:2")]
    [InlineData(true, 2, false, "0 1", "0:0 1:0.0 0:locals-")]
    [InlineData(false, 2, false, "", "0:locals+ 1:0 1:1")]
    [InlineData(false, 2, false, "0", "0:locals+ 1:0 2:0.0 1:1")]
    [InlineData(false, 2, false, "locals 0", "0:locals-")]
    [InlineData(true, 0, true, "", "0:0 0:locals!")]
    [InlineData(true, 0, true, "0 locals", "0:0 1:0.0 0:locals!")]
    [InlineData(false, 0, true, "", "0:locals!")]
    [InlineData(true, 0, false, "", "0:0")]
    [InlineData(true, 0, false, "0", "0:0 1:0.0")]
    [InlineData(false, 0, false, "", "")]
    public void VariableAt_ShouldAgreeWithTheRowCount_AtEveryOffset(bool hasExpression, int localCount, bool localsNotRecorded, string opened, string expected)
    {
        VariableNode Value(string name) => new(name, "Order", "{Order}", VariableKind.Object, [new VariableNode("Id", "System.Int32", "42", VariableKind.Primitive, [])]);
        var hit = new TraceHitEntry(BuildId, 0, 7, At(100), [.. Enumerable.Range(0, localCount).Select(i => Value($"local{i}"))])
        {
            WatchExpressions = hasExpression ? [Value("watched")] : [],
            LocalsNotRecorded = localsNotRecorded,
        };
        var key = new TraceLogHitKey(BuildId, 100, 1);
        var keys = opened.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(path => new TraceLogValueKey(key, path)).ToHashSet();

        var count = TraceLogProjection.ValueRowCount(hit, key, keys);
        var rows = Enumerable.Range(0, count).Select(offset => TraceLogProjection.VariableAt(hit, key, keys, offset)).ToList();

        Assert.Equal(expected, string.Join(' ', rows.Select(row => $"{row!.Depth}:{row.Key.Path}{Mark(row)}")));
        Assert.Null(TraceLogProjection.VariableAt(hit, key, keys, count));
        Assert.All(rows, row => Assert.Equal(row!.Key.Path != TraceLogValueKey.LocalsPath, row.IsValue));
        Assert.All(rows.Where(row => row!.LocalsCount is not null), row => Assert.Equal(localCount, row!.LocalsCount));

        static string Mark(TraceLogVariable row) => row.IsLocalsNotRecorded ? "!" : row.LocalsCount is null ? "" : row.IsExpanded ? "+" : "-";
    }

    /// <summary>
    /// Opening a recorded sequence gives, as in Values, the elements → the status row (only when not everything was recorded). The status row is not a value row and cannot be opened.
    /// </summary>
    [Fact]
    public void RowAt_ShouldPutTheStatusRow_AfterTheRecordedElements()
    {
        var project = Project(BuildId);
        VariableNode Element(int i) => new($"[{i}]", "System.Int32", i.ToString(System.Globalization.CultureInfo.InvariantCulture), VariableKind.Primitive, []);
        var samples = new VariableNode("samples", "List`1", "Count = 2340", VariableKind.Object, [Element(0), Element(1)], Sequence: new SequenceState(SequenceStatus.Taken, 2340, More: true));
        var all = new VariableNode("all", "Int32[]", "Int32[2]", VariableKind.Object, [Element(0), Element(1)], Sequence: new SequenceState(SequenceStatus.Taken, 2, More: false));
        var sources = Sources(project, Record(100, [new TraceHitEntry(BuildId, 0, 7, At(100), [samples, all])]));
        var key = new TraceLogHitKey(BuildId, 100, TraceEventNumbering.SeqOf(100, 0));

        var index = TraceLogProjection.BuildIndex(
            sources, TraceLogFilter.None, new HashSet<TraceLogHitKey> { key }, previous: null, openedValues: new HashSet<TraceLogValueKey> { new(key, "0"), new(key, "1") });

        var values = Rows(index).Skip(2).Select(row => row.Variable!).ToList();
        Assert.Equal(["samples", "[0]", "[1]", "samples", "all", "[0]", "[1]"], values.Select(value => value.Node.Name));
        Assert.Equal([null, null, null, 2, null, null, null], values.Select(value => value.SequenceRow?.Shown));
        Assert.True(values[3].SequenceRow!.IsRecorded);
        Assert.False(values[3].CanExpand);
        Assert.Equal(2, values[3].Depth);
    }

    private static IReadOnlyList<TraceLogRow> Rows(TraceLogIndex index) =>
        [.. Enumerable.Range(0, index.RowCount).Select(row => TraceLogProjection.RowAt(index, row))];

    private static RunProjectState Project(Guid buildId)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: buildId,
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("M0", statementId: 0)])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 5)]);

        return new RunProjectState(buildId, "App", map, ProjectSourceSnapshot.Unknown);
    }

    private static IReadOnlyList<TraceLogSource> Sources(RunProjectState project, params TraceTickRecord[] records) =>
        [new(RunId, project, new TraceTickHistory(records[0].TickSeq, records[^1].TickSeq, records, retainedFromTickSeq: 0, latestObservedTickSeq: records[^1].TickSeq))];

    private static TraceTickRecord Record(ulong tickSeq, IReadOnlyList<TraceHitEntry> hits) =>
        new(tickSeq, At(tickSeq), TraceEventNumbering.Numbered(tickSeq, [.. hits]), []);

    private static TraceHitEntry Hit(int statementId) =>
        new(BuildId, statementId, 1, At(0), [new VariableNode("x", "System.Int32", statementId.ToString(System.Globalization.CultureInfo.InvariantCulture), VariableKind.Primitive, [])]);

    private static DateTimeOffset At(ulong tickSeq) => DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100);
}
