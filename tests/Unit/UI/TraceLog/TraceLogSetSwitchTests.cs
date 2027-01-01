using Bunit;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>
/// The "current set changed" row of the Trace Log. Shown only from the record (CurrentSet of the Trace Tick Record), without looking at the current configuration.
/// The same rule in time order and tree order: one row at the tick of the change (one across projects), before the trace events of that tick, regardless of the filter.
/// </summary>
public sealed class TraceLogSetSwitchTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherBuildId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly HashSet<TraceLogHitKey> NothingExpanded = [];
    private static readonly ObservationSetRef Checkout = new("checkout", "Checkout");

    /// <summary>Even if the records of 2 projects change at the same tick, there is one row. It is placed before the trace events, and is shown even at a tick without trace events. It never becomes "now here".</summary>
    [Fact]
    public void TimeOrder_ShouldShowOneRowPerSwitchTick_BeforeTheEventsOfThatTick()
    {
        var index = TraceLogProjection.BuildIndex(
            [
                Source(Project(BuildId), Record(100, [Hit(0)]), Record(101, [Hit(1)], Checkout), Record(102, [], new ObservationSetRef("default", "default"))),
                Source(Project(OtherBuildId), Record(101, [], Checkout)),
            ],
            TraceLogFilter.None, NothingExpanded, previous: null);

        var rows = Rows(index);
        Assert.Equal(
            [(TraceLogRowKind.Hit, 100UL), (TraceLogRowKind.SetSwitch, 101UL), (TraceLogRowKind.Hit, 101UL), (TraceLogRowKind.SetSwitch, 102UL)],
            rows.Select(row => (row.Kind, row.TickSeq)));
        Assert.Equal([Checkout, new ObservationSetRef("default", "default")], rows.Where(row => row.Kind == TraceLogRowKind.SetSwitch).Select(row => row.SetSwitch));
        Assert.Equal(2, TraceLogProjection.Cursor(index, 102));
    }

    /// <summary>The switch row stays even when filtered by statement (to read under which set the remaining hits were recorded).</summary>
    [Fact]
    public void TimeOrder_ShouldKeepTheSwitchRow_WhenFilteredByStatement()
    {
        var sources = new[] { Source(Project(BuildId), Record(100, [Hit(0)]), Record(101, [Hit(1)], Checkout), Record(102, [Hit(0)])) };

        var index = TraceLogProjection.BuildIndex(sources, new TraceLogFilter(0, null, 0), NothingExpanded, previous: null);

        Assert.Equal(
            [TraceLogRowKind.Hit, TraceLogRowKind.SetSwitch, TraceLogRowKind.Hit],
            Rows(index).Select(row => row.Kind));
    }

    /// <summary>If the next trace event starts a new root, the switch is one row at root level (belongs to no node). The identity of the row leads back to the same row, and it never becomes the position of the tick of the Focus (the cursor).</summary>
    [Fact]
    public void Tree_ShouldShowTheSwitchAtTheRoot_BetweenTheNodes()
    {
        ExecutionNodeEntry[] nodes = [new(BuildId, 1, 0, 0, 1), new(BuildId, 2, 0, 1, 1)];
        var index = TraceTreeProjection.BuildIndex(
            [Source(Project(BuildId), Record(100, [Hit(0, node: 1)]), Record(101, [], Checkout), Record(102, [Hit(1, node: 2)]))],
            TraceLogFilter.None, NothingExpanded, new HashSet<long>(), new HashSet<TraceLogFoldKey>(), focusTickSeq: 101,
            nodeIds => [.. nodes.Where(node => nodeIds.Contains(node.NodeId))], TraceLogHead.None);

        var rows = Enumerable.Range(0, index.RowCount).Select(row => TraceTreeProjection.RowAt(index, row)).ToList();
        Assert.Equal(
            [TraceLogRowKind.MethodNode, TraceLogRowKind.Hit, TraceLogRowKind.SetSwitch, TraceLogRowKind.MethodNode, TraceLogRowKind.Hit],
            rows.Select(row => row.Kind));
        Assert.Equal((Checkout, 0, 101UL), (rows[2].SetSwitch, rows[2].Depth, rows[2].TickSeq));
        Assert.Equal(2, TraceTreeProjection.RowOf(index, TraceTreeProjection.AnchorAt(index, 2)!.Value));
        Assert.DoesNotContain(rows, row => row.Kind == TraceLogRowKind.SetSwitch && row.IsCursor);
    }

    /// <summary>In the tree too, the switch is shown at its position in time: inside a long-running node, just before the next trace event at the same depth; if the next trace event brings a node for the first time, just before the row of that node.</summary>
    [Fact]
    public void Tree_ShouldShowTheSwitchInsideANode_BeforeTheNextEventOrItsNewNode()
    {
        ExecutionNodeEntry[] nodes = [new(BuildId, 1, 0, 0, 1), new(BuildId, 2, 1, 1, 1)];
        var index = TraceTreeProjection.BuildIndex(
            [Source(
                Project(BuildId),
                Record(100, [Hit(0, node: 1)]), Record(101, [], Checkout), Record(102, [Hit(0, node: 1)]),
                Record(103, [], new ObservationSetRef("default", "default")), Record(104, [Hit(1, node: 2)]))],
            TraceLogFilter.None, NothingExpanded, new HashSet<long>(), new HashSet<TraceLogFoldKey>(), focusTickSeq: 104,
            nodeIds => [.. nodes.Where(node => nodeIds.Contains(node.NodeId))], TraceLogHead.None);

        var rows = Enumerable.Range(0, index.RowCount).Select(row => TraceTreeProjection.RowAt(index, row)).ToList();
        Assert.Equal(
            [
                TraceLogRowKind.MethodNode, TraceLogRowKind.Hit, TraceLogRowKind.SetSwitch, TraceLogRowKind.Hit,
                TraceLogRowKind.SetSwitch, TraceLogRowKind.MethodNode, TraceLogRowKind.Hit,
            ],
            rows.Select(row => row.Kind));
        Assert.Equal([(1, 101UL), (1, 103UL)], rows.Where(row => row.Kind == TraceLogRowKind.SetSwitch).Select(row => (row.Depth, row.TickSeq)));
        Assert.Equal(2, TraceTreeProjection.RowOf(index, TraceTreeProjection.AnchorAt(index, 2)!.Value));
    }

    /// <summary>The row runs in one line without columns, with the Observation Set mark at the head. Gives the id of the set switched to in data-*, and the text and time come from the pane.</summary>
    [Fact]
    public void Row_ShouldRenderTheSetName_FromThePaneText()
    {
        using var context = new BunitContext();
        var row = new TraceLogRow(TraceLogRowKind.SetSwitch, 101, DateTimeOffset.UnixEpoch, null, null, null, null, null) { SetSwitch = Checkout };

        var cut = context.Render<TraceLogRowView>(parameters => parameters.Add(p => p.Row, row).Add(p => p.SetSwitchText, name => $"set: {name}").Add(p => p.TimeText, at => $"@{at.ToUnixTimeSeconds()}"));

        Assert.Equal("101", cut.Find("[data-row-kind=setSwitch]").GetAttribute("data-tick"));
        Assert.Equal("checkout", cut.Find(".trace-set-switch").GetAttribute("data-set-id"));
        Assert.Equal(("set: Checkout", "@0"), (cut.Find(".trace-set-switch-text").TextContent, cut.Find(".trace-set-switch-time").TextContent));
        Assert.Equal("on", cut.Find(".trace-set-switch [data-mark=set]").GetAttribute("data-mark-state"));
        Assert.Empty(cut.FindAll(".trace-cell"));
    }

    private static IReadOnlyList<TraceLogRow> Rows(TraceLogIndex index) =>
        [.. Enumerable.Range(0, index.RowCount).Select(row => TraceLogProjection.RowAt(index, row))];

    /// <summary>A project of 1 file (Worker.cs) and 2 methods (M0: #0 / M1: #1).</summary>
    private static RunProjectState Project(Guid buildId)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: buildId,
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("M0", statementId: 0), InstrumentationMapFactory.Method("M1", statementId: 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 10),
            ]);

        return new RunProjectState(buildId, "App", map, ProjectSourceSnapshot.Unknown);
    }

    private static TraceLogSource Source(RunProjectState project, params TraceTickRecord[] records) =>
        new(RunId, project, new TraceTickHistory(records[0].TickSeq, records[^1].TickSeq, records, retainedFromTickSeq: 0, latestObservedTickSeq: records[^1].TickSeq));

    private static TraceTickRecord Record(ulong tickSeq, IReadOnlyList<TraceHitEntry> hits, ObservationSetRef? currentSet = null) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, hits), [], held: null, currentSet);

    private static TraceHitEntry Hit(int statementId, long node = 0) =>
        new(BuildId, statementId, 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.Int32", statementId.ToString(), VariableKind.Primitive, [])], node);
}
