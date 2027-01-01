using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Projection of the Trace Log tree: the rules for nesting the trace events of the window by their ancestor nodes (order, folding, closed nodes, filter, freshness, identity of rows). The window and the node table are built by hand.</summary>
public sealed class TraceTreeProjectionTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid OtherBuildId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly HashSet<TraceLogHitKey> NothingExpanded = [];
    private static readonly HashSet<long> NothingClosed = [];
    private static readonly HashSet<TraceLogFoldKey> NothingOpened = [];

    /// <summary>A trace event goes under its own node, and a node goes under its parent. Children are in the order of their first trace event in the window.</summary>
    [Fact]
    public void BuildIndex_ShouldNestEventsUnderTheirNodes_InFirstEventOrder()
    {
        // Under root 1 (M0), iterations 2 and 3. The hit of iteration 3 comes first.
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Iteration(2, parent: 1, statementId: 1, iteration: 1), Iteration(3, parent: 1, statementId: 1, iteration: 2)];
        var index = Build(
            nodes,
            Record(100, [Hit(2, node: 3)]),
            Record(101, [Hit(0, node: 1), Hit(2, node: 2)]));

        Assert.Equal(
            [
                (TraceLogRowKind.MethodNode, 0), (TraceLogRowKind.IterationNode, 1), (TraceLogRowKind.Hit, 2),
                (TraceLogRowKind.Hit, 1), (TraceLogRowKind.IterationNode, 1), (TraceLogRowKind.Hit, 2),
            ],
            Rows(index).Select(row => (row.Kind, row.Depth)));
        Assert.Equal([1L, 3, 2], Rows(index).Where(row => row.Node is not null).Select(row => row.Node!.NodeId));
    }

    /// <summary>Roots are ordered by node number (later trace events do not swap them).</summary>
    [Fact]
    public void BuildIndex_ShouldOrderRootsByNodeId_NotByTheirLatestEvent()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Method(2, parent: 0, statementId: 1)];
        var index = Build(nodes, Record(100, [Hit(1, node: 2)]), Record(101, [Hit(0, node: 1)]), Record(102, [Hit(1, node: 2)]));

        Assert.Equal([1L, 2], Rows(index).Where(row => row.Node is not null).Select(row => row.Node!.NodeId));
    }

    /// <summary>Trace events and losses that belong to no node are shown at root level. The position is after the last of "the roots whose first trace event in the window comes before it".</summary>
    [Fact]
    public void BuildIndex_ShouldPlaceEventsWithoutNode_AfterTheLastRootThatStartedBefore()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Method(2, parent: 0, statementId: 1)];
        var index = Build(
            nodes,
            Record(100, [Hit(2, node: 0)]),
            Record(101, [Hit(0, node: 1)]),
            Record(102, [Hit(2, node: 0)], losses: [Loss(3)]),
            Record(103, [Hit(1, node: 2)]));

        var rows = Rows(index);
        Assert.Equal(
            [TraceLogRowKind.Hit, TraceLogRowKind.MethodNode, TraceLogRowKind.Hit, TraceLogRowKind.Hit, TraceLogRowKind.Lost, TraceLogRowKind.MethodNode, TraceLogRowKind.Hit],
            rows.Select(row => row.Kind));
        Assert.Equal([100UL, 101, 101, 102, 102, 103, 103], rows.Select(row => row.TickSeq));

        // A trace event that belongs to no node names its place itself. A trace event under a node has only the line number.
        Assert.Equal((TraceLogPlaceForm.Full, 0), (rows[0].PlaceForm, rows[0].Depth));
        Assert.Equal((TraceLogPlaceForm.Line, 1), (rows[2].PlaceForm, rows[2].Depth));
    }

    /// <summary>A node without a record of its parent is shown as a root with a mark. Hits without a record of the node itself are grouped under a root with the same number.</summary>
    [Fact]
    public void BuildIndex_ShouldMakeOrphanRoots_WhenTheParentOrTheNodeItselfIsNotRecorded()
    {
        // Parent 4 of node 5 is not in the table. Node 9 is not in the table.
        ExecutionNodeEntry[] nodes = [Method(5, parent: 4, statementId: 0)];
        var index = Build(nodes, Record(100, [Hit(0, node: 5), Hit(1, node: 9), Hit(2, node: 9)]));

        var rows = Rows(index);
        Assert.Equal(
            [(TraceLogRowKind.MethodNode, 0), (TraceLogRowKind.Hit, 1), (TraceLogRowKind.MethodNode, 0), (TraceLogRowKind.Hit, 1), (TraceLogRowKind.Hit, 1)],
            rows.Select(row => (row.Kind, row.Depth)));
        Assert.Equal((5L, true, "M0"), (rows[0].Node!.NodeId, rows[0].Node!.IsOrphan, rows[0].Node!.Label));
        Assert.Equal((9L, true, string.Empty, 2), (rows[2].Node!.NodeId, rows[2].Node!.IsOrphan, rows[2].Node!.Label, rows[2].Node!.EventCount));
    }

    /// <summary>When 5 or more sibling nodes with the same entry statement continue, keeps the first 3 and the last 1 and folds those between into one row. Opening it shows all.</summary>
    [Fact]
    public void BuildIndex_ShouldFoldRunsOfSiblingsWithTheSameEntry_AndOpenThemByKey()
    {
        var nodes = new List<ExecutionNodeEntry> { Method(1, parent: 0, statementId: 0) };
        var hits = new List<TraceHitEntry>();
        for (var i = 1; i <= 6; i++)
        {
            nodes.Add(Iteration(1 + i, parent: 1, statementId: 1, iteration: i));
            hits.Add(Hit(2, node: 1 + i));
        }

        var folded = Build([.. nodes], Record(100, hits));

        var rows = Rows(folded);
        Assert.Equal(
            [
                TraceLogRowKind.MethodNode,
                TraceLogRowKind.IterationNode, TraceLogRowKind.Hit, TraceLogRowKind.IterationNode, TraceLogRowKind.Hit, TraceLogRowKind.IterationNode, TraceLogRowKind.Hit,
                TraceLogRowKind.Fold,
                TraceLogRowKind.IterationNode, TraceLogRowKind.Hit,
            ],
            rows.Select(row => row.Kind));
        var fold = rows[7].Fold!;
        Assert.Equal((2, 4L, 5L, true), (fold.Count, fold.From, fold.To, fold.IsIteration));
        Assert.Equal(new TraceLogFoldKey(1, BuildId, 1), fold.Key);
        Assert.Equal(6L, rows[8].Node!.Iteration);

        var opened = Build([.. nodes], closed: NothingClosed, openedFolds: new HashSet<TraceLogFoldKey> { fold.Key }, records: Record(100, hits));
        Assert.Equal(6, Rows(opened).Count(row => row.Kind == TraceLogRowKind.IterationNode));
        Assert.DoesNotContain(Rows(opened), row => row.Kind == TraceLogRowKind.Fold);
    }

    /// <summary>Up to 4 are not folded. Roots are not folded even if the same entry statement continues.</summary>
    [Fact]
    public void BuildIndex_ShouldNotFold_FourSiblingsOrRoots()
    {
        var roots = Enumerable.Range(1, 6).Select(i => Method(i, parent: 0, statementId: 0)).ToArray();
        var rootIndex = Build(roots, Record(100, [.. Enumerable.Range(1, 6).Select(i => Hit(0, node: i))]));
        Assert.Equal(6, Rows(rootIndex).Count(row => row.Kind == TraceLogRowKind.MethodNode));

        ExecutionNodeEntry[] four = [Method(1, parent: 0, statementId: 0), .. Enumerable.Range(1, 4).Select(i => Iteration(1 + i, parent: 1, statementId: 1, iteration: i))];
        var fourIndex = Build(four, Record(100, [.. Enumerable.Range(1, 4).Select(i => Hit(2, node: 1 + i))]));
        Assert.DoesNotContain(Rows(fourIndex), row => row.Kind == TraceLogRowKind.Fold);
    }

    /// <summary>A closed node becomes one row and holds the number of trace events inside. "Now here" points to the row of the closed node instead of the hidden trace event.</summary>
    [Fact]
    public void BuildIndex_ShouldCollapseClosedNodes_AndPointTheCursorAtTheClosedRow()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Iteration(2, parent: 1, statementId: 1, iteration: 1)];
        var open = Build(nodes, Record(100, [Hit(0, node: 1), Hit(2, node: 2), Hit(2, node: 2)]));
        Assert.Equal(5, open.RowCount);
        Assert.Equal(4, open.CursorRow);

        var closed = Build(nodes, closed: new HashSet<long> { 2 }, openedFolds: NothingOpened, records: Record(100, [Hit(0, node: 1), Hit(2, node: 2), Hit(2, node: 2)]));

        var rows = Rows(closed);
        Assert.Equal([TraceLogRowKind.MethodNode, TraceLogRowKind.Hit, TraceLogRowKind.IterationNode], rows.Select(row => row.Kind));
        Assert.Equal((true, 2), (rows[2].Node!.IsClosed, rows[2].Node!.EventCount));
        Assert.Equal(3, rows[0].Node!.EventCount);
        Assert.Equal(2, closed.CursorRow);
    }

    /// <summary>The filter narrows the set of trace events. The ancestor nodes of the remaining trace events stay as context even without trace events of their own. A node with neither trace events nor children is not shown.</summary>
    [Fact]
    public void BuildIndex_ShouldKeepAncestorsOfRemainingEvents_AndDropEmptyNodes()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Iteration(2, parent: 1, statementId: 1, iteration: 1), Method(3, parent: 0, statementId: 0)];
        var index = Build(
            nodes, new TraceLogFilter(null, null, StatementId: 2),
            Record(100, [Hit(0, node: 1), Hit(2, node: 2), Hit(0, node: 3)]));

        Assert.Equal(
            [(TraceLogRowKind.MethodNode, 1L), (TraceLogRowKind.IterationNode, 2L), (TraceLogRowKind.Hit, 0L)],
            Rows(index).Select(row => (row.Kind, row.Node?.NodeId ?? 0)));
    }

    /// <summary>Freshness is counted from the tick of the Focus (up to 10 ticks). For a node, it is that of the newest trace event below. Trace events after the tick of the Focus have no freshness, and can be told to be later.</summary>
    [Fact]
    public void RowAt_ShouldCountFreshnessFromTheFocusTick_AndMarkLaterEvents()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Method(2, parent: 0, statementId: 1)];
        var index = Build(
            nodes, TraceLogFilter.None, focusTickSeq: 105,
            Record(90, [Hit(0, node: 1)]), Record(103, [Hit(0, node: 1)]), Record(107, [Hit(1, node: 2)]));

        var rows = Rows(index);
        Assert.Equal(
            [(TraceLogRowKind.MethodNode, 2, false), (TraceLogRowKind.Hit, null, false), (TraceLogRowKind.Hit, 2, false), (TraceLogRowKind.MethodNode, null, true), (TraceLogRowKind.Hit, null, true)],
            rows.Select(row => (row.Kind, row.Fresh, row.IsAfterFocus)));

        // "Now here" is the row of the last trace event up to the tick of the Focus.
        Assert.Equal(2, index.CursorRow);
    }

    /// <summary>A node row has the short method name for a method node, and the line number of the loop head and the iteration number for an iteration node. The project is named only at a root and when it differs from the parent.</summary>
    [Fact]
    public void RowAt_ShouldDescribeNodes_ByMethodOrLoopHead_AndNameTheProjectOnlyWhenItChanges()
    {
        ExecutionNodeEntry[] nodes =
        [
            Method(1, parent: 0, statementId: 0, thread: 7),
            Iteration(2, parent: 1, statementId: 1, iteration: 4),
            new ExecutionNodeEntry(OtherBuildId, 3, 2, 0, 7),
        ];
        var other = new TraceHitEntry(OtherBuildId, 0, 9, At(0), [], 3);
        var index = TraceTreeProjection.BuildIndex(
            [Source(Project(BuildId, "App"), Record(100, [Hit(0, node: 1, thread: 7), Hit(2, node: 2, thread: 7)])), Source(Project(OtherBuildId, "Lib"), Record(100, [other]))],
            TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, 100, Collect(nodes), TraceLogHead.None);

        var rows = Rows(index);
        var root = rows[0].Node!;
        Assert.Equal(("M0", 4, 0L, 7, "App"), (root.Label, root.Line, root.Iteration, root.ThreadId, root.ProjectName));
        var loop = rows.Single(row => row.Kind == TraceLogRowKind.IterationNode).Node!;
        Assert.Equal((string.Empty, 10, 4L, (string?)null), (loop.Label, loop.Line, loop.Iteration, loop.ProjectName));
        var crossed = rows.Single(row => row.Node?.NodeId == 3);
        Assert.Equal(("Lib", 2), (crossed.Node!.ProjectName, crossed.Depth));
    }

    /// <summary>
    /// Trace events are viewed in number order across projects, so a called node in another project comes after the hit of the calling line
    /// (even if the called side comes first in the order of the sources).
    /// </summary>
    [Fact]
    public void BuildIndex_ShouldOrderEventsBySeq_AcrossProjects()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 1), new ExecutionNodeEntry(OtherBuildId, 2, 1, 0, 1)];
        var called = new TraceHitEntry(OtherBuildId, 0, 1, At(0), [], 2, Seq: 42);
        var index = TraceTreeProjection.BuildIndex(
            [Source(Project(OtherBuildId, "Data"), Record(100, [called])), Source(Project(BuildId, "Web"), Record(100, [Hit(1, node: 1) with { Seq = 41 }]))],
            TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, 100, Collect(nodes), TraceLogHead.None);

        Assert.Equal(
            [(TraceLogRowKind.MethodNode, 1L), (TraceLogRowKind.Hit, 41L), (TraceLogRowKind.MethodNode, 2L), (TraceLogRowKind.Hit, 42L)],
            Rows(index).Select(row => (row.Kind, row.Kind == TraceLogRowKind.Hit ? (long)row.Hit!.Key.HitSeq : row.Node!.NodeId)));
    }

    /// <summary>Expanding a hit lists the value tree as equal-height rows under the hit (the depth starts one below the hit).</summary>
    [Fact]
    public void BuildIndex_ShouldAddVariableRows_UnderAnExpandedHit()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0)];
        var index = TraceTreeProjection.BuildIndex(
            [Source(Project(BuildId, "App"), Record(100, [Hit(0, node: 1), Hit(0, node: 1)]))],
            TraceLogFilter.None, new HashSet<TraceLogHitKey> { new(BuildId, 100, TraceEventNumbering.SeqOf(100, 0)) }, NothingClosed, NothingOpened, 100, Collect(nodes), TraceLogHead.None);

        var rows = Rows(index);
        Assert.Equal(
            [(TraceLogRowKind.MethodNode, 0), (TraceLogRowKind.Hit, 1), (TraceLogRowKind.Variable, 2), (TraceLogRowKind.Variable, 2), (TraceLogRowKind.Hit, 1)],
            rows.Select(row => (row.Kind, row.Depth)));
        Assert.True(rows[1].Hit!.IsExpanded);
        Assert.Equal(1, rows[2].Variable!.LocalsCount);
        Assert.Equal("x", rows[3].Variable!.Node.Name);
    }

    /// <summary>The identity of a row points to the same row after a redraw (even if earlier rows left the window and the row number changed). A row that left the window is not found.</summary>
    [Fact]
    public void RowOf_ShouldFindTheSameRow_AfterEarlierRowsLeftTheWindow()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Method(2, parent: 0, statementId: 1)];
        var before = Build(nodes, Record(100, [Hit(0, node: 1)]), Record(101, [Hit(0, node: 1)]), Record(102, [Hit(1, node: 2)]));
        var nodeAnchor = TraceTreeProjection.AnchorAt(before, 3)!.Value;
        var hitAnchor = TraceTreeProjection.AnchorAt(before, 4)!.Value;
        var goneAnchor = TraceTreeProjection.AnchorAt(before, 1)!.Value;

        var after = Build(nodes, Record(101, [Hit(0, node: 1)]), Record(102, [Hit(1, node: 2)]));

        Assert.Equal(2, TraceTreeProjection.RowOf(after, nodeAnchor));
        Assert.Equal(3, TraceTreeProjection.RowOf(after, hitAnchor));
        Assert.Null(TraceTreeProjection.RowOf(after, goneAnchor));
    }

    /// <summary>The head notice rows (such as the record of the run being incomplete) come first in the tree too, and count in the row numbers.</summary>
    [Fact]
    public void BuildIndex_ShouldPutHeadRowsFirst()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0)];
        var head = new TraceLogHead([], [], IsHeadTruncated: true, null);
        var index = TraceTreeProjection.BuildIndex(
            [Source(Project(BuildId, "App"), Record(100, [Hit(0, node: 1)]))],
            TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, 100, Collect(nodes), head);

        Assert.Equal([TraceLogRowKind.HeadNotice, TraceLogRowKind.MethodNode, TraceLogRowKind.Hit], Rows(index).Select(row => row.Kind));
        Assert.Equal(2, index.CursorRow);
    }

    /// <summary>The headline of a collapsed method node is only the Watch Expression values of the first hit directly under it (Locals are not shown), and the line number of that hit. An open node has none.</summary>
    [Fact]
    public void BuildIndex_ShouldHeadlineClosedMethodNodes_WithWatchExpressionValuesOfTheirFirstDirectHit()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Worker.cs").WithMethod(0, "M0", statementId: 0).WithStatement(0, startLine: 4, endLine: 4)
            .Build();
        var project = run.Projects.Single();
        TraceHitEntry HitWith(string id) => new(
            project.BuildId, 0, 1, At(0),
            [new VariableNode("count", "System.Int32", "3", VariableKind.Primitive, [])], 1) { WatchExpressions = [new VariableNode("order.Id", "System.Int32", id, VariableKind.Primitive, [])] };
        ExecutionNodeEntry[] nodes = [new(project.BuildId, 1, 0, 0, 1)];

        IReadOnlyList<TraceLogSource> sources = [Source(project, Record(100, [HitWith("42")]), Record(101, [HitWith("43")]))];

        // Only a collapsed node has headline values. The values are those of the first hit, with the line number of that hit.
        var closed = TraceTreeProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, new HashSet<long> { 1 }, NothingOpened, 101, Collect(nodes), TraceLogHead.None);
        var node = Rows(closed)[0].Node!;
        Assert.Equal(["order.Id"], node.Headline.Select(value => value.Name));
        Assert.Equal("42", node.Headline[0].Summary);
        Assert.Equal(4, node.HeadlineLine);

        // An open node has none (the same hit is shown in the row directly under it).
        var open = TraceTreeProjection.BuildIndex(sources, TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, 101, Collect(nodes), TraceLogHead.None);
        Assert.Empty(Rows(open)[0].Node!.Headline);
        Assert.Equal(0, Rows(open)[0].Node!.HeadlineLine);
    }

    /// <summary>The node of a method whose loops could not be analyzed gets a mark (to tell why there are no iteration nodes). Other nodes do not.</summary>
    [Fact]
    public void BuildIndex_ShouldMarkMethodNodes_WhoseLoopsWereNotAnalyzed()
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            files: [InstrumentationMapFactory.File("Worker.cs", [InstrumentationMapFactory.Method("M0", statementId: 0), InstrumentationMapFactory.Method("M1", statementId: 1)])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 10)],
            loopUnanalyzedEntryStatementIds: [1]);
        var project = new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown);
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0), Method(2, parent: 1, statementId: 1)];

        var index = TraceTreeProjection.BuildIndex(
            [Source(project, Record(100, [Hit(0, node: 1), Hit(1, node: 2)]))],
            TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, 100, Collect(nodes), TraceLogHead.None);

        Assert.Equal([false, true], Rows(index).Where(row => row.Node is not null).Select(row => row.Node!.IsLoopUnanalyzed));
    }

    /// <summary>If the window and the view are the same, returns the previous index as is. If the tick of the Focus only advanced after the last trace event, the sequence stays and only the freshness gets older.</summary>
    [Fact]
    public void BuildIndex_ShouldReturnThePreviousIndex_WhenNothingChanged_AndOnlyAgeFreshness_WhenTheFocusTickAdvanced()
    {
        ExecutionNodeEntry[] nodes = [Method(1, parent: 0, statementId: 0)];
        var sources = new[] { Source(Project(BuildId, "App"), Record(100, [Hit(0, node: 1)]), Record(101, [Hit(0, node: 1)])) };
        TraceTreeIndex Next(ulong focus, TraceTreeIndex? previous, bool isViewUnchanged = true) => TraceTreeProjection.BuildIndex(
            sources, TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, focus, Collect(nodes), TraceLogHead.None, previous, isViewUnchanged);

        var first = Next(101, previous: null);
        var same = Next(101, first);
        var later = Next(104, same);

        Assert.Same(first, same);
        Assert.Same(first.Lines, later.Lines);
        Assert.Equal([0, 1, 0], Rows(first).Select(row => row.Fresh));
        Assert.Equal([3, 4, 3], Rows(later).Select(row => row.Fresh));
        Assert.Equal(first.CursorRow, later.CursorRow);

        // When the tick of the Focus goes back between trace events (pinned), the "now here" row and the freshness of nodes change, so it is rebuilt.
        var pinned = Next(100, later);
        Assert.Equal(1, pinned.CursorRow);
        Assert.Equal([0, 0, null], Rows(pinned).Select(row => row.Fresh));
        Assert.Equal([false, false, true], Rows(pinned).Select(row => row.IsAfterFocus));

        // When told that the view changed, rebuilds even if the window is the same.
        var closed = TraceTreeProjection.BuildIndex(
            sources, TraceLogFilter.None, NothingExpanded, new HashSet<long> { 1 }, NothingOpened, 100, Collect(nodes), TraceLogHead.None, pinned, isViewUnchanged: false);
        Assert.Equal([TraceLogRowKind.MethodNode], Rows(closed).Select(row => row.Kind));
    }

    /// <summary>A sequence built by reusing the containers of the previous index is the same as one built from scratch (even if the window advances or shrinks, no previous content remains).</summary>
    [Fact]
    [Trait("Cache", "TraceTreeProjection.BuildIndex")]
    [Trait("Cache", "TraceTreeProjection.Reuse")]
    public void BuildIndex_ShouldBuildTheSameRows_WhenRecyclingThePreviousIndex()
    {
        ExecutionNodeEntry[] nodes =
        [
            Method(1, parent: 0, statementId: 0), Method(2, parent: 1, statementId: 1), Method(3, parent: 1, statementId: 1), Method(4, parent: 0, statementId: 1),
            .. Enumerable.Range(5, 6).Select(id => Method(id, parent: 1, statementId: 1)),
        ];
        var project = Project(BuildId, "App");
        TraceTickRecord[] records =
        [
            Record(100, [Hit(0, node: 1), Hit(1, node: 2), Hit(2, node: 0)]),
            Record(101, [Hit(1, node: 3), Hit(1, node: 4)], losses: [Loss(3)]),
            Record(102, [.. Enumerable.Range(5, 6).Select(id => Hit(1, node: id))]),
            Record(103, [Hit(0, node: 1)]),
        ];
        TraceTreeIndex Next(TraceTickRecord[] window, TraceTreeIndex? previous) => TraceTreeProjection.BuildIndex(
            [Source(project, window)], TraceLogFilter.None, NothingExpanded, NothingClosed, NothingOpened, window[^1].TickSeq, Collect(nodes), TraceLogHead.None, previous, isViewUnchanged: true);
        static string Shape(TraceTreeIndex index) => string.Join(
            " | ",
            Rows(index).Select(row => $"{row.Kind} d{row.Depth} t{row.TickSeq} n{row.Node?.NodeId} c{row.Node?.EventCount} f{row.Fold?.Count} fresh{row.Fresh} cur{row.IsCursor}"));

        // The window grows → shrinks as its start is evicted → becomes just one record.
        TraceTickRecord[][] windows = [records[..2], records, records[1..], records[3..]];
        TraceTreeIndex? previous = null;
        foreach (var window in windows)
        {
            var recycled = Next(window, previous);
            Assert.Equal(Shape(Next(window, previous: null)), Shape(recycled));
            Assert.Equal(recycled.CursorRow, Next(window, previous: null).CursorRow);
            previous = recycled;
        }

        // The empty index is shared, so its containers are not used even if it is passed.
        Next(records, TraceTreeIndex.Empty);
        Assert.Equal(0, TraceTreeIndex.Empty.RowCount);
    }

    private static TraceTreeIndex Build(ExecutionNodeEntry[] nodes, params TraceTickRecord[] records) =>
        Build(nodes, TraceLogFilter.None, records);

    private static TraceTreeIndex Build(ExecutionNodeEntry[] nodes, TraceLogFilter filter, params TraceTickRecord[] records) =>
        Build(nodes, filter, focusTickSeq: records[^1].TickSeq, records);

    private static TraceTreeIndex Build(ExecutionNodeEntry[] nodes, TraceLogFilter filter, ulong focusTickSeq, params TraceTickRecord[] records) =>
        TraceTreeProjection.BuildIndex(
            [Source(Project(BuildId, "App"), records)], filter, NothingExpanded, NothingClosed, NothingOpened, focusTickSeq, Collect(nodes), TraceLogHead.None);

    private static TraceTreeIndex Build(ExecutionNodeEntry[] nodes, IReadOnlySet<long> closed, IReadOnlySet<TraceLogFoldKey> openedFolds, params TraceTickRecord[] records) =>
        TraceTreeProjection.BuildIndex(
            [Source(Project(BuildId, "App"), records)], TraceLogFilter.None, NothingExpanded, closed, openedFolds, records[^1].TickSeq, Collect(nodes), TraceLogHead.None);

    private static IReadOnlyList<TraceLogRow> Rows(TraceTreeIndex index) =>
        [.. Enumerable.Range(0, index.RowCount).Select(row => TraceTreeProjection.RowAt(index, row))];

    /// <summary>Stands in for the node table. From the node numbers of trace events, returns the nodes up to the ancestors in the table, in number order (the same contract as the reader).</summary>
    private static Func<IEnumerable<long>, IReadOnlyList<ExecutionNodeEntry>> Collect(ExecutionNodeEntry[] nodes) => nodeIds =>
    {
        var table = nodes.ToDictionary(node => node.NodeId);
        var collected = new SortedDictionary<long, ExecutionNodeEntry>();
        foreach (var nodeId in nodeIds)
        {
            var current = nodeId;
            while (current > 0 && !collected.ContainsKey(current) && table.TryGetValue(current, out var node))
            {
                collected.Add(current, node);
                current = node.ParentNodeId;
            }
        }

        return [.. collected.Values];
    };

    /// <summary>A project of 1 file (Worker.cs) and 2 methods (M0: #0 / M1: #1, #2).</summary>
    private static RunProjectState Project(Guid buildId, string name)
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

        return new RunProjectState(buildId, name, map, ProjectSourceSnapshot.Unknown);
    }

    private static TraceLogSource Source(RunProjectState project, params TraceTickRecord[] records) =>
        new(RunId, project, new TraceTickHistory(records[0].TickSeq, records[^1].TickSeq, records, retainedFromTickSeq: 0, latestObservedTickSeq: records[^1].TickSeq));

    private static TraceTickRecord Record(ulong tickSeq, IReadOnlyList<TraceHitEntry>? hits = null, IReadOnlyList<ObservationLossEntry>? losses = null) =>
        new(tickSeq, At(tickSeq), TraceEventNumbering.Numbered(tickSeq, hits ?? []), losses ?? []);

    private static TraceHitEntry Hit(int statementId, long node, int thread = 1) =>
        new(BuildId, statementId, thread, At(0), [new VariableNode("x", "System.Int32", statementId.ToString(), VariableKind.Primitive, [])], node);

    private static ExecutionNodeEntry Method(long nodeId, long parent, int statementId, int thread = 1) => new(BuildId, nodeId, parent, statementId, thread);

    private static ExecutionNodeEntry Iteration(long nodeId, long parent, int statementId, long iteration) => new(BuildId, nodeId, parent, statementId, 1, iteration);

    private static ObservationLossEntry Loss(long count) => ObservationLossEntry.FromSource(BuildId, ObservationLossKind.TraceEvent, 90, 99, count);

    private static DateTimeOffset At(ulong tickSeq) => DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100);
}
