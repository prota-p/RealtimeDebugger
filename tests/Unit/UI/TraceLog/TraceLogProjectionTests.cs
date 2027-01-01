using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>The rules of the Trace Log index (cumulative sum of the row counts per tick) and of lazily building rows. The window is a hand-built sequence of Trace Tick Records.</summary>
public sealed class TraceLogProjectionTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherBuildId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly HashSet<TraceLogHitKey> NothingExpanded = [];

    /// <summary>One flat list without rows between ticks: the trace events of a tick in the order they happened, then a loss without a number after the last of them (before the next tick). A tick without content has no rows.</summary>
    [Fact]
    public void BuildIndex_ShouldLayOutOneFlatList_WithoutSeparatingTicks()
    {
        var project = Project(BuildId);
        var index = TraceLogProjection.BuildIndex(
            [Source(project, Record(100, [Hit(0, thread: 7), Hit(1, thread: 9)], waits: [Enter(0, thread: 7)], losses: [Loss(3)]), Record(101), Record(102, [Hit(2)]))],
            TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.Equal(5, index.RowCount);
        Assert.False(index.IsHeadTruncated);
        var rows = Rows(index);
        Assert.Equal(
            [TraceLogRowKind.Hit, TraceLogRowKind.Hit, TraceLogRowKind.WaitStart, TraceLogRowKind.Lost, TraceLogRowKind.Hit],
            rows.Select(row => row.Kind));
        Assert.Equal([100UL, 100, 100, 100, 102], rows.Select(row => row.TickSeq));

        // The location is resolved from the Map (file / line / method). The keys of the jump target (run / build / file) and the tick of the fact are carried with it.
        var second = rows[1];
        Assert.Equal(new TraceLogLocation(RunId, BuildId, "App", 1, 0, "Worker.cs", 10, "M1", 100), second.Location);
        Assert.Equal(9, second.Hit!.ThreadId);
        Assert.Equal(new TraceLogHitKey(BuildId, 100, TraceEventNumbering.SeqOf(100, 1)), second.Hit.Key);
        Assert.Equal(7, rows[2].Wait!.ThreadId);
        Assert.Equal(3, rows[3].Loss!.Count);
    }

    /// <summary>A row number out of range (the list asked before the row count was updated) does not throw, and gives a notice row that points to nothing.</summary>
    [Fact]
    public void RowAt_ShouldFallBackToANoticeRow_WhenOutOfRange()
    {
        var index = TraceLogProjection.BuildIndex(Sources(Project(BuildId), Record(100, [Hit(0)])), TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.Equal(
            [TraceLogRowKind.HeadNotice, TraceLogRowKind.HeadNotice, TraceLogRowKind.HeadNotice],
            new[] { TraceLogProjection.RowAt(index, -1), TraceLogProjection.RowAt(index, index.RowCount), TraceLogProjection.RowAt(TraceLogIndex.Empty, 0) }.Select(row => row.Kind));
    }

    /// <summary>A loss for the whole run (the mark of observations that could not be recorded) is a fact that never disappears, so it is shown in the first row regardless of the window and the filter.</summary>
    [Fact]
    public void BuildIndex_ShouldPutRunNotRecordedRowFirst_WhenTheRunHasUnrecordedObservations()
    {
        UnrecordedObservation[] unrecorded = [new(UnrecordedObservationReason.InvalidRecord, null, null, 100)];
        var index = TraceLogProjection.BuildIndex(
            [Source(Project(BuildId), Record(100, [Hit(0)]))],
            new TraceLogFilter(null, null, StatementId: 1), NothingExpanded, previous: null, unrecorded);

        // Even if the filter leaves 0 hit rows, the row of the run mark stays.
        Assert.Equal(1, index.RowCount);
        Assert.Equal(1, index.HeadRowCount);
        Assert.Equal(TraceLogRowKind.RunNotRecorded, TraceLogProjection.RowAt(index, 0).Kind);
    }

    /// <summary>What could not be read in an opened Recording (unreadable projects, broken lines) is shown in the row after the run mark. The head notice of the window comes after that.</summary>
    [Fact]
    public void BuildIndex_ShouldPutRecordingNotReadRow_AfterTheRunNotRecordedRow()
    {
        UnrecordedObservation[] unrecorded = [new(UnrecordedObservationReason.InvalidTick, null, null, 5)];
        RecordingProjectReadIssue[] issues = [new(OtherBuildId, "Lib", RecordingProjectReadStatus.Broken, RecordingMapState.NotBundled, 0)];
        var index = TraceLogProjection.BuildIndex(
            [Source(Project(BuildId), Record(100, [Hit(0)]))], TraceLogFilter.None, NothingExpanded, previous: null, unrecorded, issues);

        Assert.Equal(2, index.HeadRowCount);
        Assert.Equal(
            [TraceLogRowKind.RunNotRecorded, TraceLogRowKind.RecordingNotRead, TraceLogRowKind.Hit],
            Enumerable.Range(0, 3).Select(row => TraceLogProjection.RowAt(index, row).Kind));
    }

    /// <summary>A Recording where only the node records could not be read shows the same single row too (projects and nodes together do not add rows). The text says that trace events are shown but their parents are unknown.</summary>
    [Fact]
    public void BuildIndex_ShouldPutRecordingNotReadRow_WhenOnlyTheExecutionNodesWereNotRead()
    {
        var nodeIssue = new RecordingNodeReadIssue(RecordingExecutionNodesReadStatus.Restored, UnreadableLines: 3);
        RecordingProjectReadIssue[] issues = [new(OtherBuildId, "Lib", RecordingProjectReadStatus.Broken, RecordingMapState.NotBundled, 0)];
        TraceLogSource[] sources = [Source(Project(BuildId), Record(100, [Hit(0)]))];

        var nodesOnly = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, previous: null, nodeReadIssue: nodeIssue);
        var both = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, previous: null, readIssues: issues, nodeReadIssue: nodeIssue);

        Assert.Equal((1, TraceLogRowKind.RecordingNotRead), (nodesOnly.HeadRowCount, TraceLogProjection.RowAt(nodesOnly, 0).Kind));
        Assert.Equal((1, TraceLogRowKind.RecordingNotRead), (both.HeadRowCount, TraceLogProjection.RowAt(both, 0).Kind));

        var text = new EnglishUiText();
        Assert.Equal(
            "Parts of this recording could not be read: execution nodes: 3 unreadable line(s). Events are shown, but the calls they belong to may be unknown.",
            text.TraceLogRecordingNotRead([], nodeIssue));
        Assert.Equal(
            "Parts of this recording could not be read: Lib: its files are broken; execution nodes: the file belongs to another run."
            + " Absence here may not mean it did not run. Events are shown, but the calls they belong to may be unknown.",
            text.TraceLogRecordingNotRead(issues, new RecordingNodeReadIssue(RecordingExecutionNodesReadStatus.OtherRun, 0)));
    }

    /// <summary>For a run that disconnected without a notice, what came after the last received tick is unknown. Even without the run mark, the first row says that the record is incomplete.</summary>
    [Fact]
    public void BuildIndex_ShouldPutRunNotRecordedRow_WhenTheRunDisconnectedWithoutAnEndNotice()
    {
        var disconnected = TraceLogProjection.BuildIndex(
            [Source(Project(BuildId), Record(100, [Hit(0)]))], TraceLogFilter.None, NothingExpanded, previous: null,
            unrecorded: [], end: new RunEnd(RunEndKind.Disconnected, 100));
        var completed = TraceLogProjection.BuildIndex(
            [Source(Project(BuildId), Record(100, [Hit(0)]))], TraceLogFilter.None, NothingExpanded, previous: null,
            unrecorded: [], end: new RunEnd(RunEndKind.Completed, 100));

        Assert.True(disconnected.HasRunNotice);
        Assert.Equal(TraceLogRowKind.RunNotRecorded, TraceLogProjection.RowAt(disconnected, 0).Kind);
        Assert.False(completed.HasRunNotice);
        Assert.Equal(0, completed.HeadRowCount);
    }

    [Fact]
    public void BuildIndex_ShouldShowNoRunNotRecordedRow_WhenTheRunIsComplete()
    {
        var index = TraceLogProjection.BuildIndex(
            [Source(Project(BuildId), Record(100, [Hit(0)]))], TraceLogFilter.None, NothingExpanded, previous: null, unrecorded: []);

        Assert.Equal(0, index.HeadRowCount);
        Assert.Equal(TraceLogRowKind.Hit, TraceLogProjection.RowAt(index, 0).Kind);
    }

    /// <summary>A log row shows the location next to the file, so the method name is the short form (ui/overview.md「全体レイアウト」).</summary>
    [Fact]
    public void Rows_ShouldShortenMethodName_InLocation()
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            files:
            [
                InstrumentationMapFactory.File("BlueEnemyTank.cs",
                [
                    InstrumentationMapFactory.Method("UnityDebuggee.BlueEnemyTank.TakeHit(Shell)", statementId: 0),
                    InstrumentationMapFactory.Method("UnityDebuggee.BlueEnemyTank.Jolt()", statementId: 1),
                ]),
            ],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 198)]);
        var project = new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown);

        var index = TraceLogProjection.BuildIndex(
            [Source(project, Record(100, [Hit(0, thread: 7)]))], TraceLogFilter.None, NothingExpanded, previous: null);

        var hit = Assert.Single(Rows(index), row => row.Kind == TraceLogRowKind.Hit);
        Assert.Equal(("BlueEnemyTank.cs", "TakeHit(Shell)"), (hit.Location!.File, hit.Location.Method));
    }

    /// <summary>The end of a wait is a WaitEnd row. Its time is the real time of the row itself (not the at of the tick), and it has the reason for leaving and the milliseconds actually waited.</summary>
    [Fact]
    public void Rows_ShouldRenderWaitEnd_WithOwnTimestampReasonAndWaitedMs()
    {
        var project = Project(BuildId);
        var waitedAt = At(100).AddMilliseconds(37);
        var index = TraceLogProjection.BuildIndex(
            [Source(project, Record(100, waits: [Waited(0, thread: 7, waitMs: 250, waitedAt)]))],
            TraceLogFilter.None, NothingExpanded, previous: null);

        var waited = Assert.Single(Rows(index), row => row.Kind == TraceLogRowKind.WaitEnd);
        Assert.Equal((waitedAt, 7, (int?)250, (WaitEndReason?)WaitEndReason.Elapsed), (waited.At, waited.Wait!.ThreadId, waited.Wait.WaitedMs, waited.Wait.Reason));
        Assert.Equal(((int?)250, false), (waited.Wait.LimitMs, waited.Wait.IsInfinite));
        Assert.Equal(0, waited.Location!.StatementId);
    }

    /// <summary>Filtering by the statement of the Focus leaves only its hits and waits. lost is a fact of the whole project, so it stays. Ticks without a match disappear.</summary>
    [Fact]
    public void BuildIndex_ShouldFilterByStatement_AndDropTicksWithoutMatches()
    {
        var project = Project(BuildId);
        var sources = Sources(project, Record(100, [Hit(0), Hit(1)], losses: [Loss(3)]), Record(102, [Hit(2)]));

        var byStatement = TraceLogProjection.BuildIndex(sources, new TraceLogFilter(0, null, 1), NothingExpanded, previous: null);
        Assert.Equal([TraceLogRowKind.Hit, TraceLogRowKind.Lost], Rows(byStatement).Select(row => row.Kind));
        Assert.Equal(1, Rows(byStatement)[0].Location!.StatementId);

        // Filtering by method leaves the statements of that method (#1 and #2) across ticks.
        var byMethod = TraceLogProjection.BuildIndex(sources, new TraceLogFilter(0, 1, null), NothingExpanded, previous: null);
        Assert.Equal([100UL, 100, 102], Rows(byMethod).Select(row => row.TickSeq));
        Assert.Equal([1, 2], Rows(byMethod).Where(row => row.Kind == TraceLogRowKind.Hit).Select(row => row.Location!.StatementId));
    }

    /// <summary>
    /// When the window slides, the row counts of the records in the previous index (same reference) are copied, and only the new ticks are counted.
    /// The number of rows evicted at the start is used to correct the scroll position while not following.
    /// </summary>
    [Fact]
    public void BuildIndex_ShouldReuseRowCounts_AndReportEvictedRows_WhenWindowSlides()
    {
        var project = Project(BuildId);
        // By contract records are immutable, but only this test adds to the hit sequence afterwards, to observe "did not recount".
        var mutableHits = new List<TraceHitEntry> { Hit(0), Hit(1) };
        var first = Record(100, [Hit(0)]);
        var second = new TraceTickRecord(102, At(102), mutableHits, []);
        var third = Record(103, [Hit(2)]);
        var previous = TraceLogProjection.BuildIndex(Sources(project, first, second), TraceLogFilter.None, NothingExpanded, previous: null);
        Assert.Equal(1 + 2, previous.RowCount);

        mutableHits.Add(Hit(2));
        var next = TraceLogProjection.BuildIndex(Sources(project, second, third), TraceLogFilter.None, NothingExpanded, previous);

        Assert.Equal(1, next.EvictedRowCount);
        Assert.Equal(2 + 1, next.RowCount);
    }

    /// <summary>Rows built by carrying over the previous index are the same as rows built from scratch (even if the window grows, the start is evicted, or the expansion changes).</summary>
    [Fact]
    [Trait("Cache", "TraceLogProjection.BuildIndex")]
    [Trait("Cache", "TraceLogProjection.Merge")]
    public void BuildIndex_ShouldBuildTheSameRows_WithAndWithoutThePreviousIndex()
    {
        var project = Project(BuildId);
        TraceTickRecord[] records =
        [
            Record(100, [Hit(0), Hit(1)]),
            Record(101, [Hit(2)], losses: [Loss(3)]),
            Record(103, [Hit(0)], waits: [Enter(1, thread: 2)]),
            Record(104, [Hit(1), Hit(2), Hit(0)]),
        ];
        var expandedSecond = new HashSet<TraceLogHitKey> { new(BuildId, 101, TraceEventNumbering.SeqOf(101, 0)) };
        (TraceTickRecord[] Window, HashSet<TraceLogHitKey> Expanded)[] steps =
        [
            (records[..2], NothingExpanded), (records, NothingExpanded), (records, expandedSecond), (records[1..], expandedSecond), (records[3..], NothingExpanded),
        ];
        static string Shape(TraceLogIndex index) => string.Join(
            " | ", Rows(index).Select(row => $"{row.Kind} t{row.TickSeq} s{row.Location?.StatementId} v{row.Variable?.Node.Name} x{row.Hit?.IsExpanded}"));

        TraceLogIndex? previous = null;
        foreach (var (window, expanded) in steps)
        {
            var reused = TraceLogProjection.BuildIndex(Sources(project, window), TraceLogFilter.None, expanded, previous);
            var fresh = TraceLogProjection.BuildIndex(Sources(project, window), TraceLogFilter.None, expanded, previous: null);

            Assert.Equal(Shape(fresh), Shape(reused));
            previous = reused;
        }
    }

    /// <summary>When the filter changes, recounts without using the previous index (no eviction correction either).</summary>
    [Fact]
    public void BuildIndex_ShouldRecount_WhenFilterChanges()
    {
        var project = Project(BuildId);
        var sources = Sources(project, Record(100, [Hit(0), Hit(1)]));
        var previous = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, previous: null);

        var next = TraceLogProjection.BuildIndex(sources, new TraceLogFilter(0, null, 1), NothingExpanded, previous);

        Assert.Equal(2, previous.RowCount);
        Assert.Equal(1, next.RowCount);
        Assert.Equal(0, next.EvictedRowCount);
    }

    /// <summary>If what came before the start of the window is missing, puts one notice row at the head (for anything earlier, see the session files).</summary>
    [Fact]
    public void BuildIndex_ShouldPrependHeadNotice_WhenHistoryIsTruncated()
    {
        var project = Project(BuildId);
        var history = new TraceTickHistory(1, 100, [Record(100, [Hit(0)])], retainedFromTickSeq: 50, latestObservedTickSeq: 100);

        var index = TraceLogProjection.BuildIndex([new TraceLogSource(RunId, project, history)], TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.True(index.IsHeadTruncated);
        Assert.Equal(2, index.RowCount);
        Assert.Equal([TraceLogRowKind.HeadNotice, TraceLogRowKind.Hit], Rows(index).Select(row => row.Kind));
    }

    /// <summary>
    /// The order of the values of a hit is the same as in the Values pane (Watch Expression results first in the order they were set, then all Locals; ui/overview.md「Trace Log」). The hit record holds the origin, and the current intent (binding) is not needed.
    /// Even if an expression is the very name of a Locals variable (`order`), the `order` on the Locals side is not dropped. The rows of the expansion are also counted on the reordered tree.
    /// </summary>
    [Fact]
    public void Hit_ShouldOrderValuesLikeTheValuesPane()
    {
        var project = Project(BuildId);
        var count = new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, []);
        var orderSummary = new VariableNode("order", "Order", "{Order}", VariableKind.Object, []);
        var userName = new VariableNode("user.Name", "System.String", "\"alice\"", VariableKind.String, []);
        var orderEvaluated = new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Id", "System.Int32", "42", VariableKind.Primitive, [])]);
        var sources = Sources(project, Record(100, [new TraceHitEntry(BuildId, 0, 7, At(100), [count, orderSummary]) { WatchExpressions = [userName, orderEvaluated] }]));
        var key = new TraceLogHitKey(BuildId, 100, TraceEventNumbering.SeqOf(100, 0));

        var index = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, new HashSet<TraceLogHitKey> { key }, previous: null, openedValues: new HashSet<TraceLogValueKey> { new(key, "1"), new(key, TraceLogValueKey.LocalsPath) });
        var rows = Rows(index);

        Assert.Equal(["user.Name", "order", "count", "order"], rows[0].Hit!.Variables.Select(variable => variable.Name));
        Assert.Same(orderEvaluated, rows[0].Hit!.Variables[1]);
        Assert.Same(orderSummary, rows[0].Hit!.Variables[3]);
        // The first 2 are the expression group, and only these are shown in the row (the expanded tree shows all).
        Assert.Equal(2, rows[0].Hit!.ExpressionCount);
        // The reordered sequence is a different object each time it is built, but the rows are equal as values (not redrawn).
        Assert.Equal(rows[0], TraceLogProjection.RowAt(index, 0));
        // The nameless row is the Locals group row.
        Assert.Equal([("user.Name", 0), ("order", 0), ("Id", 1), ("", 0), ("count", 1), ("order", 1)], rows.Skip(1).Select(row => (row.Variable!.Node.Name, row.Variable.Depth)));
    }

    /// <summary>
    /// Even if an expression starts with the name of a variable of the same hit, it is not put under the variable, and is listed as is at the root of the expression group (the expanded tree has the same order).
    /// The reordered sequence is remembered per hit and not rebuilt.
    /// </summary>
    [Fact]
    public void Hit_ShouldKeepExpressionsAsRoots_EvenWhenTheyStartWithAVariable()
    {
        var project = Project(BuildId);
        var order = new VariableNode("order", "Order", "{Order}", VariableKind.Object, [new VariableNode("Lines", "List", "Count = 2", VariableKind.Object, [])]);
        var count = new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, []);
        var total = new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, []);
        var castId = new VariableNode("((Shop.Order)order).Id", "System.Int32", "42", VariableKind.Primitive, []);
        var sources = Sources(project, Record(100, [new TraceHitEntry(BuildId, 0, 7, At(100), [order, count]) { WatchExpressions = [total, castId] }]));
        var key = new TraceLogHitKey(BuildId, 100, TraceEventNumbering.SeqOf(100, 0));

        var index = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, new HashSet<TraceLogHitKey> { key }, previous: null, openedValues: new HashSet<TraceLogValueKey> { new(key, "2"), new(key, TraceLogValueKey.LocalsPath) });
        var rows = Rows(index);

        Assert.Equal(["order.Total", "((Shop.Order)order).Id", "order", "count"], rows[0].Hit!.Variables.Select(variable => variable.Name));
        Assert.Equal(2, rows[0].Hit!.ExpressionCount);
        Assert.Equal(
            [("order.Total", 0), ("((Shop.Order)order).Id", 0), ("", 0), ("order", 1), ("Lines", 2), ("count", 1)],
            rows.Skip(1).Select(row => (row.Variable!.Node.Name, row.Variable.Depth)));
        Assert.Same(rows[0].Hit!.Variables, TraceLogProjection.RowAt(index, 0).Hit!.Variables);
    }

    /// <summary>A statement without Watch Expressions is not reordered (uses the sequence of the hit as is, and rows equal as values are not redrawn).</summary>
    [Fact]
    public void Hit_ShouldKeepTheHitVariables_WhenThereIsNoWatchExpression()
    {
        var project = Project(BuildId);
        var hit = Hit(0);
        var index = TraceLogProjection.BuildIndex(Sources(project, Record(100, [hit])), TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.Same(hit.Locals, TraceLogProjection.RowAt(index, 0).Hit!.Variables);
        Assert.Equal(0, TraceLogProjection.RowAt(index, 0).Hit!.ExpressionCount);
        Assert.Equal(TraceLogProjection.RowAt(index, 0), TraceLogProjection.RowAt(index, 0));
    }

    /// <summary>Multiple projects of the run of the Focus are merged per tick, and within a tick they are ordered by number across projects.</summary>
    [Fact]
    public void BuildIndex_ShouldMergeProjects_ByTickAndSeq()
    {
        var first = Project(BuildId);
        var other = Project(OtherBuildId);

        // Tick 102 happened in the order 10201 of other → 10202 of first → 10203 of other.
        var index = TraceLogProjection.BuildIndex(
            [
                Source(first, Record(100, [Hit(0)]), Record(102, [Hit(0) with { Seq = 10202 }])),
                Source(other, Record(101, [Hit(0)]), Record(102, [Hit(0) with { Seq = 10201 }, Hit(1) with { Seq = 10203 }])),
            ],
            TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.Equal([(100UL, 10001UL), (101UL, 10101UL), (102UL, 10201UL), (102UL, 10202UL), (102UL, 10203UL)], Rows(index).Select(row => (row.TickSeq, row.Hit!.Key.HitSeq)));
    }

    /// <summary>A loss row is placed at the number where the drop started (after the trace events before that number), and a loss without a number at the end of the tick.</summary>
    [Fact]
    public void RowAt_ShouldPlaceLosses_AtTheirFirstSeq()
    {
        var first = Project(BuildId);
        var other = Project(OtherBuildId);
        // The loss without a number (internal) goes to the end even though it is earlier, in the record of first. The loss of other starts at 10004 (no trace events after it).
        var internalLoss = ObservationLossEntry.FromSource(BuildId, ObservationLossKind.Internal, 100, 100, 1);
        var dropped = ObservationLossEntry.FromSource(OtherBuildId, ObservationLossKind.TraceEvent, 100, 100, 2, firstSeq: 10004);

        var index = TraceLogProjection.BuildIndex(
            [
                Source(first, Record(100, [Hit(0) with { Seq = 10001 }, Hit(1) with { Seq = 10003 }], losses: [internalLoss])),
                Source(other, Record(100, [Hit(2) with { Seq = 10002 }], losses: [dropped])),
            ],
            TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.Equal(
            ["Hit 10001", "Hit 10002", "Hit 10003", "Lost 2", "Lost 1"],
            Rows(index).Select(row => row.Kind switch
            {
                TraceLogRowKind.Hit => $"Hit {row.Hit!.Key.HitSeq}",
                TraceLogRowKind.Lost => $"Lost {row.Loss!.Count}",
                _ => row.Kind.ToString(),
            }));
    }

    /// <summary>"Now here" is the row of the last trace event up to the tick of the Focus: a tick without rows, and one with only a loss, leave it at the last trace event of the largest tick below (the same as the tree).</summary>
    [Fact]
    public void Cursor_ShouldBeTheLastTraceEvent_UpToTheTickOfTheFocus()
    {
        // Rows: 0 = the hit of 100, 1 and 2 = the hits of 102, 3 = the loss of 102, 4 = the loss of 103, 5 = the wait of 104. Tick 101 has no rows.
        TraceTickRecord[] records =
            [Record(100, [Hit(0)]), Record(101), Record(102, [Hit(0), Hit(1)], losses: [Loss(1)]), Record(103, losses: [Loss(2)]), Record(104, waits: [Enter(0, thread: 1)])];
        var index = TraceLogProjection.BuildIndex(Sources(Project(BuildId), records), TraceLogFilter.None, NothingExpanded, previous: null);

        ulong[] ticks = [99, 100, 101, 102, 103, 104, 999];
        Assert.Equal([null, 0, 0, 2, 2, 5, 5], ticks.Select(tick => TraceLogProjection.Cursor(index, tick)));
        Assert.Null(TraceLogProjection.Cursor(TraceLogIndex.Empty, 100));
    }

    /// <summary>
    /// If a hit is selected, "now here" is its row, not the last trace event of its tick. If the filter leaves it out, it is the last trace event up to the tick of the Focus.
    /// The value rows of an opened hit are counted in the position, but are never "now here" themselves.
    /// </summary>
    [Fact]
    public void Cursor_ShouldBeTheSelectedHit_OrTheLastTraceEvent_WhenTheFilterLeavesItOut()
    {
        var project = Project(BuildId);
        var sources = Sources(project, Record(100, [Hit(0)]), Record(102, [Hit(0), Hit(1), Hit(2)]));
        TraceLogHitKey Key(int position) => new(BuildId, 102, TraceEventNumbering.SeqOf(102, position));
        var expanded = new HashSet<TraceLogHitKey> { Key(0), Key(2) };

        var plain = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, previous: null);
        var opened = TraceLogProjection.BuildIndex(sources, TraceLogFilter.None, expanded, previous: null);
        var filtered = TraceLogProjection.BuildIndex(sources, new TraceLogFilter(0, null, 0), NothingExpanded, previous: null);

        Assert.Equal((int?)2, TraceLogProjection.Cursor(plain, 102, Key(1)));
        Assert.Equal((int?)1, TraceLogProjection.Cursor(filtered, 102, Key(1)));
        Assert.Equal(Key(1), Rows(opened)[TraceLogProjection.Cursor(opened, 102, Key(1))!.Value].Hit?.Key);
        Assert.Equal(Key(2), Rows(opened)[TraceLogProjection.Cursor(opened, 102)!.Value].Hit?.Key);
    }

    /// <summary>When the start of the window is missing, the notice row takes the 1st row, so the position of "now here" shifts by that much.</summary>
    [Fact]
    public void Cursor_ShouldAccountForTheHeadNoticeRow()
    {
        var project = Project(BuildId);
        var records = new[] { Record(100, [Hit(0)]), Record(102, [Hit(0)]) };
        var truncated = new TraceLogSource(RunId, project, new TraceTickHistory(1, 102, records, retainedFromTickSeq: 100, latestObservedTickSeq: 102));
        var index = TraceLogProjection.BuildIndex([truncated], TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.True(index.IsHeadTruncated);
        Assert.Equal((int?)1, TraceLogProjection.Cursor(index, 100));
        Assert.Equal((TraceLogRowKind.Hit, 100UL), (Rows(index)[1].Kind, Rows(index)[1].TickSeq));
    }

    [Fact]
    public void BuildIndex_ShouldBeEmpty_WithoutSources()
    {
        var index = TraceLogProjection.BuildIndex([], TraceLogFilter.None, NothingExpanded, previous: null);

        Assert.Equal(0, index.RowCount);
        Assert.False(index.IsHeadTruncated);
    }

    private static IReadOnlyList<TraceLogRow> Rows(TraceLogIndex index) =>
        [.. Enumerable.Range(0, index.RowCount).Select(row => TraceLogProjection.RowAt(index, row))];

    /// <summary>A project of 1 file (Worker.cs) and 2 methods (M0: #0 / M1: #1, #2).</summary>
    private static RunProjectState Project(Guid buildId)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: buildId,
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("M0", statementId: 0), InstrumentationMapFactory.Method("M1", statementId: 1)])],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 10),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 12),
            ]);

        return new RunProjectState(buildId, "App", map, ProjectSourceSnapshot.Unknown);
    }

    private static IReadOnlyList<TraceLogSource> Sources(RunProjectState project, params TraceTickRecord[] records) => [Source(project, records)];

    private static TraceLogSource Source(RunProjectState project, params TraceTickRecord[] records) =>
        new(RunId, project, new TraceTickHistory(records[0].TickSeq, records[^1].TickSeq, records, retainedFromTickSeq: 0, latestObservedTickSeq: records[^1].TickSeq));

    private static TraceTickRecord Record(
        ulong tickSeq,
        IReadOnlyList<TraceHitEntry>? hits = null,
        IReadOnlyList<TraceEventEntry>? waits = null,
        IReadOnlyList<ObservationLossEntry>? losses = null) =>
        new(tickSeq, At(tickSeq), TraceEventNumbering.Numbered(tickSeq, [.. hits ?? [], .. waits ?? []]), losses ?? []);

    private static TraceHitEntry Hit(int statementId, int thread = 1) =>
        new(BuildId, statementId, thread, At(0), [new VariableNode("x", "System.Int32", statementId.ToString(), VariableKind.Primitive, [])]);

    private static WaitStartEntry Enter(int statementId, int thread) => new(BuildId, statementId, thread, At(0), LimitMs: null);

    private static WaitEndEntry Waited(int statementId, int thread, int waitMs, DateTimeOffset at) =>
        new(BuildId, statementId, thread, at, WaitEndReason.Elapsed, waitMs, LimitMs: waitMs);

    private static ObservationLossEntry Loss(long count) => ObservationLossEntry.FromSource(BuildId, ObservationLossKind.TraceEvent, 90, 99, count);

    private static DateTimeOffset At(ulong tickSeq) => DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100);
}
