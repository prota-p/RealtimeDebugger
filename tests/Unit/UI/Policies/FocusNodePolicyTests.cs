using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// The rule for whether the node or the hit of the Focus still exists in the read source (pure functions): the span of a node, the hit at that position, the code of a node, whether to release.
/// "When it is evaluated and who releases" belongs to <c>FocusNodePolicyPaneTests</c>. The window and the node table are built by hand.
/// </summary>
public sealed class FocusNodePolicyTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherBuildId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>
    /// The span of a node is the ticks of the first and last trace events under the node (including descendant nodes) within the window. Wait Events and trace events of other projects count too.
    /// Even without a record of the node, there is a span if a trace event points to its number. None if there is no trace event under it at all.
    /// </summary>
    [Fact]
    public void SpanOf_ShouldCoverDescendantsWaitsAndOtherProjects()
    {
        var (store, run) = Source();

        // The hit directly under node 1 is only at tick 10; the span comes from the trace events of its descendants (iteration 2, node 3 of another project). The first is the wait of iteration 2 (tick 5), the last is the hit of node 3 (tick 60).
        Assert.Equal(new ExecutionNodeSpan(5, 60), FocusNodePolicy.SpanOf(store, run, 1));
        Assert.Equal(new ExecutionNodeSpan(5, 60), FocusNodePolicy.SpanOf(store, run, 2));
        Assert.Equal(new ExecutionNodeSpan(60, 60), FocusNodePolicy.SpanOf(store, run, 3));
        Assert.Equal(new ExecutionNodeSpan(50, 50), FocusNodePolicy.SpanOf(store, run, 4));
        // Node 9 is not in the table, but the hit at tick 20 points to its number.
        Assert.Equal(new ExecutionNodeSpan(20, 20), FocusNodePolicy.SpanOf(store, run, 9));
        Assert.Null(FocusNodePolicy.SpanOf(store, run, 77));

        store.TraceTickHistorySource = (_, _, _, _) => null;
        Assert.Null(FocusNodePolicy.SpanOf(store, run, 1));
    }

    /// <summary>A hit is looked up by number from the record of that tick of that project. None if there is no record or no hit with that number (including the number of a wait).</summary>
    [Fact]
    public void HitAt_ShouldFindTheHitBySeq_InTheProjectAndTheTick()
    {
        var (store, _) = Source();

        Assert.Equal(2, FocusNodePolicy.HitAt(store, RunId, BuildId, 10, TraceEventNumbering.SeqOf(10, 1))!.StatementId);
        Assert.Equal(0, FocusNodePolicy.HitAt(store, RunId, BuildId, 10, TraceEventNumbering.SeqOf(10, 0))!.StatementId);
        Assert.Equal(OtherBuildId, FocusNodePolicy.HitAt(store, RunId, OtherBuildId, 60, TraceEventNumbering.SeqOf(60, 0))!.BuildId);
        Assert.Null(FocusNodePolicy.HitAt(store, RunId, BuildId, 10, TraceEventNumbering.SeqOf(10, 2)));
        Assert.Null(FocusNodePolicy.HitAt(store, RunId, BuildId, 5, TraceEventNumbering.SeqOf(5, 0)));
        Assert.Null(FocusNodePolicy.HitAt(store, RunId, BuildId, 11, TraceEventNumbering.SeqOf(10, 0)));
        Assert.Null(FocusNodePolicy.HitAt(store, RunId, OtherBuildId, 10, TraceEventNumbering.SeqOf(10, 0)));
    }

    /// <summary>The code of a node: for a method node, the method of the entry statement (no statement is selected); for an iteration node, the head statement of the loop (no method is selected). None if the node's project is absent or the entry statement is not in the Map.</summary>
    [Fact]
    public void CodeOf_ShouldBeTheMethod_ForMethodNodes_AndTheLoopHead_ForIterationNodes()
    {
        var (_, run) = Source();

        Assert.Equal(new FocusPlace(RunId, BuildId, 0, 0, null), FocusNodePolicy.CodeOf(run, new ExecutionNodeEntry(BuildId, 1, 0, 0, 1)));
        Assert.Equal(new FocusPlace(RunId, BuildId, 0, 1, null), FocusNodePolicy.CodeOf(run, new ExecutionNodeEntry(BuildId, 4, 0, 1, 1)));
        Assert.Equal(new FocusPlace(RunId, BuildId, 0, null, 2), FocusNodePolicy.CodeOf(run, new ExecutionNodeEntry(BuildId, 2, 1, 2, 1, Iteration: 1)));
        Assert.Equal(new FocusPlace(RunId, OtherBuildId, 0, 0, null), FocusNodePolicy.CodeOf(run, new ExecutionNodeEntry(OtherBuildId, 3, 2, 0, 1)));
        Assert.Null(FocusNodePolicy.CodeOf(run, new ExecutionNodeEntry(Guid.NewGuid(), 5, 0, 0, 1)));
        Assert.Null(FocusNodePolicy.CodeOf(run, new ExecutionNodeEntry(BuildId, 6, 0, 9, 1)));
    }

    /// <summary>Looks up one node in the node table (the node with that number, not an ancestor). None if not in the table.</summary>
    [Fact]
    public void FindNode_ShouldReturnTheNodeItself()
    {
        var (store, _) = Source();

        Assert.Equal(new ExecutionNodeEntry(OtherBuildId, 3, 2, 0, 1), FocusNodePolicy.FindNode(store, RunId, 3));
        Assert.Null(FocusNodePolicy.FindNode(store, RunId, 9));
    }

    /// <summary>
    /// Whether to release: a node, when the window no longer has a trace event under it. A hit, when the record of the tick of the Focus no longer has a hit of the statement of the Focus at that position (a hit of another statement is treated as none).
    /// Not released if neither is selected. Released if the run is not in the read source.
    /// </summary>
    [Fact]
    public void IsGone_ShouldTellWhetherTheNodeOrTheHitLeftTheSource()
    {
        var (store, _) = Source();
        var focus = new FocusState(NullLogger<FocusState>.Instance);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        Assert.False(FocusNodePolicy.IsGone(store, focus));

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 1);
        Assert.False(FocusNodePolicy.IsGone(store, focus));
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 77);
        Assert.True(FocusNodePolicy.IsGone(store, focus));

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 2, tickSeq: 10, TraceEventNumbering.SeqOf(10, 1));
        Assert.False(FocusNodePolicy.IsGone(store, focus));
        // The first trace event of tick 10 is a hit of statement 0.
        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 2, tickSeq: 10, TraceEventNumbering.SeqOf(10, 0));
        Assert.True(FocusNodePolicy.IsGone(store, focus));
        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 2, tickSeq: 11, TraceEventNumbering.SeqOf(10, 1));
        Assert.True(FocusNodePolicy.IsGone(store, focus));

        focus.SelectExecutionNode(Guid.NewGuid(), BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 1);
        Assert.True(FocusNodePolicy.IsGone(store, focus));
    }

    /// <summary>Even when the previous cache is passed, the span of a node is the same as when they are not (the head of the window advances, the node is switched, the trace events disappear).</summary>
    [Fact]
    [Trait("Cache", "FocusNodePolicy.SpanOf")]
    public void SpanOf_ShouldReturnTheSameSpan_WithAndWithoutThePreviousCache()
    {
        var (store, run) = Source();
        var all = store.TraceTickHistorySource!;
        var cache = new ExecutionNodeSpanCache();
        (ulong RetainedFrom, long NodeId)[] steps = [(0, 1), (0, 2), (6, 1), (11, 1), (11, 4), (51, 4), (61, 1), (0, 9), (0, 77), (0, 3)];

        foreach (var (retainedFrom, nodeId) in steps)
        {
            store.TraceTickHistorySource = (runId, buildId, from, to) => all(runId, buildId, Math.Max(from, retainedFrom), to);

            Assert.Equal(FocusNodePolicy.SpanOf(store, run, nodeId), FocusNodePolicy.SpanOf(store, run, nodeId, cache));
        }
    }

    /// <summary>
    /// Even when the previous answer is passed, whether to release is the same as when it is not (the last trace event leaves the window, the node is switched, the read source is switched, switched to a hit, the selection is cleared).
    /// While the record of the last trace event is in the window, the whole window is not read.
    /// </summary>
    [Fact]
    [Trait("Cache", "FocusNodePolicy.IsGone")]
    public void IsGone_ShouldAnswerTheSame_WithAndWithoutThePreviousCache_AndSkipTheScanWhileTheLastEventRemains()
    {
        var (store, _) = Source();
        var (otherStore, _) = Source();
        var all = store.TraceTickHistorySource!;
        ulong retainedFrom = 0;
        var scans = 0;
        store.TraceTickHistorySource = (runId, buildId, from, to) =>
        {
            scans += from == to ? 0 : 1;
            return all(runId, buildId, Math.Max(from, retainedFrom), to);
        };
        var focus = new FocusState(NullLogger<FocusState>.Instance);
        var cache = new ExecutionNodeSpanCache();
        void Same(StubObservationState source) => Assert.Equal(FocusNodePolicy.IsGone(source, focus), FocusNodePolicy.IsGone(source, focus, cache));

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 1);
        Same(store);
        scans = 0;
        Assert.False(FocusNodePolicy.IsGone(store, focus, cache));
        retainedFrom = 55;
        Assert.False(FocusNodePolicy.IsGone(store, focus, cache));
        Assert.Equal(0, scans);

        // When the last trace event (tick 60) leaves the window, scans again and answers "gone".
        retainedFrom = 61;
        Same(store);
        Assert.True(FocusNodePolicy.IsGone(store, focus, cache));

        retainedFrom = 0;
        (long NodeId, StubObservationState Source)[] steps = [(1, store), (4, store), (77, store), (4, store), (4, otherStore), (1, store)];
        foreach (var (nodeId, source) in steps)
        {
            focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId);
            Same(source);
        }

        // The last trace event of node 4 is at tick 50. With node 4 still remembered, the window advances and only node 4 leaves.
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 4);
        Same(store);
        retainedFrom = 51;
        Same(store);
        Assert.True(FocusNodePolicy.IsGone(store, focus, cache));

        retainedFrom = 0;
        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 2, tickSeq: 10, TraceEventNumbering.SeqOf(10, 1));
        Same(store);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        Same(store);
    }

    /// <summary>
    /// A run with 2 projects (tick 100). Nodes: 1 = method (statement 0), 2 = iteration under 1 (head statement 2), 3 = method of another project under 2, 4 = root method (statement 1).
    /// Window: a wait of node 2 at tick 5, hits of statement 0 (node 1) and statement 2 (node 2) at tick 10, a hit of node 9, not in the table, at tick 20, a hit of node 4 at tick 50, and a hit of node 3 at tick 60 of the other project.
    /// </summary>
    private static (StubObservationState Store, RunState Run) Source()
    {
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            files: [InstrumentationMapFactory.File("Worker.cs", methods: [InstrumentationMapFactory.Method("Work", 0), InstrumentationMapFactory.Method("Loop", 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 8),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 9),
            ]);
        var otherMap = InstrumentationMapFactory.Map(
            buildId: OtherBuildId,
            projectStableKey: "src/Lib",
            files: [InstrumentationMapFactory.File("Lib.cs", methods: [InstrumentationMapFactory.Method("Call", 0)])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0)]);
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        run.GetOrAddProject(OtherBuildId, () => new RunProjectState(OtherBuildId, "Lib", otherMap, ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(100, DateTimeOffset.UnixEpoch);

        TraceTickRecord[] records =
        [
            Record(5, waits: [new WaitEndEntry(BuildId, 2, 1, DateTimeOffset.UnixEpoch, WaitEndReason.Elapsed, 10, LimitMs: 10, ExecutionNodeId: 2)]),
            Record(10, hits: [Hit(BuildId, 0, node: 1), Hit(BuildId, 2, node: 2)]),
            Record(20, hits: [Hit(BuildId, 1, node: 9)]),
            Record(50, hits: [Hit(BuildId, 1, node: 4)]),
        ];
        TraceTickRecord[] otherRecords = [Record(60, hits: [Hit(OtherBuildId, 0, node: 3)])];

        var store = new StubObservationState
        {
            ExecutionNodes = ExecutionNodeTable.Restore(
            [
                new ExecutionNodeEntry(BuildId, 1, 0, 0, 1),
                new ExecutionNodeEntry(BuildId, 2, 1, 2, 1, Iteration: 1),
                new ExecutionNodeEntry(OtherBuildId, 3, 2, 0, 1),
                new ExecutionNodeEntry(BuildId, 4, 0, 1, 1),
            ]),
            TraceTickHistorySource = (runId, buildId, from, to) => runId != RunId ? null : History(buildId == BuildId ? records : otherRecords, from, to),
        };
        store.Add(run);
        return (store, run);
    }

    private static TraceTickHistory History(TraceTickRecord[] records, ulong from, ulong to) =>
        new(from, to, [.. records.Where(record => record.TickSeq >= from && record.TickSeq <= to)], retainedFromTickSeq: 0, latestObservedTickSeq: to);

    private static TraceTickRecord Record(ulong tickSeq, TraceHitEntry[]? hits = null, TraceEventEntry[]? waits = null) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, [.. hits ?? [], .. waits ?? []]), []);

    private static TraceHitEntry Hit(Guid buildId, int statementId, long node) =>
        new(buildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [], node);
}
