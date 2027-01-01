using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.Tests.Fixtures.Observation;
using static RealtimeDebugger.Tests.Unit.UI.TraceLog.TraceLogPaneHarness;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>Locks in the Trace Log pane with a stub store (including a stub window) and the real renderer (bUnit). The rules of the index and rows belong to <c>TraceLogProjectionTests</c>.</summary>
public sealed class TraceLogPaneTests
{
    private const string RecordingId = "2026-09-09_120000";

    /// <summary>
    /// Only selecting a place does not filter. Clicking a breadcrumb level cuts the place of the Focus at that level and filters by it. The pane remembers the filter depth, and the filter follows when the Focus moves.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldNotNarrow_UntilACrumbIsPressed_AndNarrowUpToThePressedCrumb()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        var window = new List<TraceTickRecord> { Record(100, Hit(0), Hit(1)) };
        store.TraceTickHistorySource = (runId, buildId, from, to) => runId == RunId && buildId == BuildId ? History(window) : null;
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var cut = context.Render<TraceLogPane>();

        // file 0 (Worker.cs) is selected but not filtered: both #0 and #1 are shown. The breadcrumbs line up the place of the Focus (project › file).
        var pane = cut.Find("[data-pane-content=TraceLog]");
        Assert.Equal("all", pane.GetAttribute("data-place-depth"));
        Assert.Equal(["0", "1"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-stmt-id")));
        Assert.Equal(["all", "project", "file"], cut.FindAll("[data-crumbs=place] [data-crumb]").Select(crumb => crumb.GetAttribute("data-crumb")));
        Assert.Equal("Worker.cs", cut.Find("[data-crumbs=place] [data-crumb=file]").TextContent);

        // The first level says what it stops filtering by (the two groups differ).
        Assert.Equal("Show events of all statements, in the observation set or not", cut.Find("[data-crumbs=set] [data-crumb=all]").GetAttribute("title"));
        Assert.Equal("Show events of every place", cut.Find("[data-crumbs=place] [data-crumb=all]").GetAttribute("title"));
        Assert.Equal("Tracepoint hit", cut.Find("[data-row-kind=hit] [data-mark=trace] title").TextContent);

        // Click the file level → only the trace events of file 0.
        cut.Find("[data-crumbs=place] [data-crumb=file]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["0"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-stmt-id"))), UnitTimeouts.Hang);
        Assert.Equal("file", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-place-depth"));
        Assert.Equal("true", cut.Find("[data-crumbs=place] [data-crumb=file]").GetAttribute("data-selected"));

        // When the place of the Focus moves to another file, filters by that file at the same depth.
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        cut.WaitForAssertion(() => Assert.Equal(["1"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-stmt-id"))), UnitTimeouts.Hang);

        // When the Focus goes down only to the project, filters by the finest level the Focus has (project).
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("project", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-place-depth"));
                Assert.Equal(2, cut.FindAll("[data-row-kind=hit]").Count);
            },
            UnitTimeouts.Hang);

        cut.Find("[data-crumbs=place] [data-crumb=all]").Click();
        cut.WaitForAssertion(() => Assert.Equal("all", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-place-depth")), UnitTimeouts.Hang);
    }

    /// <summary>
    /// Clicking the set level (all › current set) leaves only the trace events of statements that have a row in the current set (including statements whose row is off). There is no choice to change the set.
    /// When the current set changes (a fact of the configuration), the filter stays and becomes the statements of the new set.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldNarrowByTheCurrentSet_OnTheSetCrumb_AndFollowTheCurrentSet()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets(
        [
            new ObservationSet(ObservationSet.DefaultId, ObservationSet.DefaultId, [new ObservationSetRow("src/App", 0, new TraceIntent(Enabled: false, []), Wait: null, null)]),
            new ObservationSet("orders", "Orders", [new ObservationSetRow("src/App", 1, TraceIntent.On, Wait: null, null)]),
        ])));
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0), Hit(1))]);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        Assert.Equal("false", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-set-filter"));
        Assert.Equal(2, cut.FindAll("[data-row-kind=hit]").Count);

        // The set level → only the statements with a row in the current set (default) (#0; included even though its row is off).
        cut.Find("[data-crumbs=set] [data-crumb=set]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["0"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-stmt-id"))), UnitTimeouts.Hang);
        Assert.Equal("true", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-set-filter"));

        Assert.Empty(cut.FindAll("[data-set-switch]"));

        // The current set changes → the filter stays and becomes the statement of the new set (#1).
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(2, AcceptedObservationConfiguration.FromSets(
        [
            new ObservationSet(ObservationSet.DefaultId, ObservationSet.DefaultId, [new ObservationSetRow("src/App", 0, new TraceIntent(Enabled: false, []), Wait: null, null)]),
            new ObservationSet("orders", "Orders", [new ObservationSetRow("src/App", 1, TraceIntent.On, Wait: null, null)]),
        ], "orders")));
        store.Raise(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("Orders", cut.Find("[data-crumbs=set] [data-crumb=set]").TextContent);
                Assert.Equal(["1"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-stmt-id")));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// Tree order (initial): trace events go under their nodes, and ▸ closes / opens a node row. A stretch of 5 or more nodes with the same entry statement is folded into one row, which opens on click.
    /// Switching the order gives the flat time order (only the trace events).
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldShowTheTree_CloseNodes_OpenFolds_AndSwitchToTimeOrder()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        var nodes = new List<ExecutionNodeEntry> { new(BuildId, 1, 0, 0, 1) };
        var hits = new List<TraceHitEntry> { Hit(0, node: 1) };
        for (var i = 1; i <= 6; i++)
        {
            nodes.Add(new ExecutionNodeEntry(BuildId, 1 + i, 1, 1, 1, i));
            hits.Add(Hit(1, node: 1 + i));
        }

        store.ExecutionNodes = ExecutionNodeTable.Restore(nodes);
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, [.. hits])]);
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<TraceLogPane>();

        // 1 root, its hit, 3 iteration nodes + 1 fold row + the last one (1 hit each).
        Assert.Equal("tree", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-order"));
        Assert.Equal(["1"], cut.FindAll("[data-row-kind=methodNode]").Select(row => row.GetAttribute("data-node-id")));
        Assert.Equal(["2", "3", "4", "7"], cut.FindAll("[data-row-kind=iterationNode]").Select(row => row.GetAttribute("data-node-id")));
        Assert.Equal("2", cut.Find("[data-row-kind=fold]").GetAttribute("data-fold-count"));
        // A hit in the tree names only its line number. "Now here" is the row of the last trace event up to the tick of the Focus.
        Assert.All(cut.FindAll("[data-row-kind=hit] [data-row-target=place]"), place => Assert.Equal("line", place.GetAttribute("data-place-form")));
        Assert.Equal("hit", cut.Find("[data-cursor=true]").GetAttribute("data-row-kind"));
        // A node row starts with the kind mark (method, iteration), and the open / close control is after the name (the column of marks at the row heads tells the shape of the tree).
        Assert.Equal("method", cut.Find("[data-row-kind=methodNode] [data-column=place] > :first-child").GetAttribute("data-node-kind"));
        Assert.All(cut.FindAll("[data-row-kind=iterationNode] [data-column=place] > :first-child"), kind => Assert.Equal("iteration", kind.GetAttribute("data-node-kind")));
        Assert.All(cut.FindAll("[data-node-kind]"), kind => Assert.NotEmpty(kind.GetAttribute("title")!));
        Assert.All(cut.FindAll("[data-node-id] [data-column=place] > :last-child"), last => Assert.Equal("toggle-node", last.GetAttribute("data-row-action")));

        // Click the fold row → all 6 iterations.
        cut.Find("[data-row-kind=fold]").Click();
        cut.WaitForAssertion(() => Assert.Equal(6, cut.FindAll("[data-row-kind=iterationNode]").Count), UnitTimeouts.Hang);

        // Close an iteration node → its hit disappears, and the node row holds the number of trace events inside.
        cut.Find("[data-node-id='2'] [data-row-action=toggle-node]").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("true", cut.Find("[data-node-id='2']").GetAttribute("data-closed"));
                Assert.Equal("1", cut.Find("[data-node-id='2'] [data-node-events]").GetAttribute("data-node-events"));
                Assert.Equal(6, cut.FindAll("[data-row-kind=hit]").Count);
            },
            UnitTimeouts.Hang);

        // Switch to time order → no node rows, only the 7 hits.
        cut.SelectTimeOrder();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("time", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-order"));
                Assert.Equal(Enumerable.Repeat("hit", 7), cut.FindAll("[data-row-kind]").Select(row => row.GetAttribute("data-row-kind")));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>Trace events after the tick of the Focus are shown too (a click moves forward). They get a mark that tells they are later, and no freshness mark.</summary>
    [Fact]
    public void TraceLogPane_ShouldShowEventsAfterTheFocusTick_Marked()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0)), Record(101, Hit(0)), Record(105, Hit(0))]);
        focus.SelectRun(RunId, BuildId, fileIndex: null);

        var cut = context.Render<TraceLogPane>();

        // The tick of the run is 101. The hits at 100 and 101 have freshness, and the hit at 105 is a later trace event.
        Assert.Equal(["1", "0", null], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-fresh")));
        Assert.Equal([null, null, "true"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-after-focus")));
    }

    /// <summary>If there is a loss for the whole run (observations that could not be recorded), the first row says "the record of this run is incomplete". The reason and the first tick are in the text too.</summary>
    [Fact]
    public void TraceLogPane_ShouldShowRunNotRecordedRowFirst_WhenTheRunHasUnrecordedObservations()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        run.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, null, null, 100)]);
        store.Add(run);
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var cut = context.Render<TraceLogPane>();

        Assert.Equal("true", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-run-incomplete"));
        var first = cut.FindAll(".trace-row")[0];
        Assert.Equal("runNotRecorded", first.GetAttribute("data-row-kind"));
        Assert.Contains("incomplete", first.TextContent);
        Assert.Contains("from tick 100", first.TextContent);
    }

    /// <summary>
    /// What could not be written only to the session files (read by AI) is not a loss in the record of this screen. The first row shows it but does not say "the record is incomplete",
    /// and the run is not counted among the runs with an incomplete record.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldNotCallTheRecordIncomplete_WhenOnlyTheSessionFilesMissSomething()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        run.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.NotWrittenToSession, BuildId, "App", null)]);
        store.Add(run);
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var cut = context.Render<TraceLogPane>();

        Assert.False(run.IsRecordIncomplete);
        Assert.Equal("false", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-run-incomplete"));
        var first = cut.FindAll(".trace-row")[0];
        Assert.Equal("runNotRecorded", first.GetAttribute("data-row-kind"));
        Assert.DoesNotContain("incomplete", first.TextContent);
        Assert.Contains("session files", first.TextContent);
    }

    /// <summary>Only when filtered down to the statement in time order, hit rows do not show the place (the breadcrumbs indicate the same thing). Shown if not filtered.</summary>
    [Fact]
    public void TraceLogPane_ShouldOmitLocation_OnlyWhenNarrowedToTheStatement_InTimeOrder()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SelectStatement(0);
        var cut = context.Render<TraceLogPane>();
        cut.SelectTimeOrder();

        var hit = cut.Find("[data-row-kind=hit]");
        Assert.NotNull(hit.QuerySelector(".trace-location"));
        Assert.NotNull(hit.QuerySelector(".trace-method"));

        cut.Find("[data-crumbs=place] [data-crumb=statement]").Click();
        cut.WaitForAssertion(
            () =>
            {
                var row = cut.Find("[data-row-kind=hit]");
                Assert.Null(row.QuerySelector(".trace-location"));
                Assert.Null(row.QuerySelector(".trace-method"));
                // The meaning of the row (which statement) stays in data-*, and a click can jump to it.
                Assert.Equal("0", row.GetAttribute("data-stmt-id"));
                Assert.NotEmpty(row.QuerySelector("[data-column=time]")!.TextContent);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>A tick notification rereads the window, and rows of the new tick are added. Expanding a hit adds the value tree rows directly under it.</summary>
    [Fact]
    public void TraceLogPane_ShouldAppendRowsOnTick_AndExpandVariables()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        store.Add(run);
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();
        Assert.Equal("1", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count"));

        window.Add(Record(101, Hit(0)));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        cut.WaitForAssertion(() => Assert.Equal("2", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count")), UnitTimeouts.Hang);

        cut.FindAll("[data-row-action=expand]")[0].Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal("true", cut.Find("[data-row-kind=hit][data-tick='100']").GetAttribute("data-expanded"));
                Assert.Equal(["x"], cut.FindAll("[data-row-kind=variable] .trace-var-name").Select(name => name.TextContent));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// When a change of the Focus switches the list to the empty state (VirtualizedList is disposed), the renders and notifications around it throw no exception.
    /// In the real app, a click on a statement → 0 rows by the filter → the JS call to follow the end touched the disposed part, and the whole host crashed.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldSurviveSwitchingToEmptyState_OnFocusChange()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        store.Add(run);
        var window = new List<TraceTickRecord> { Record(100, Hit(0)) };
        store.TraceTickHistorySource = (_, _, _, _) => History(window);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();
        cut.Find("[data-crumbs=place] [data-crumb=file]").Click();
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count")), UnitTimeouts.Hang);

        // The Focus moves to a file without hits → 0 rows (the list is removed). Rendering continues at the tick notification after that.
        focus.SelectFile(RunId, BuildId, fileIndex: 1);
        cut.WaitForAssertion(() => Assert.Equal("0", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count")), UnitTimeouts.Hang);
        window.Add(Record(101, Hit(1)));
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        cut.WaitForAssertion(() => Assert.Equal("1", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count")), UnitTimeouts.Hang);
    }

    /// <summary>If the run has ended and the window cannot be read, there are no rows and the empty state is shown (a Recording covers the Trace Log of an ended run).</summary>
    [Fact]
    public void TraceLogPane_ShouldShowEmptyState_WhenRunEndedAndWindowIsGone()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = Run();
        run.MarkTerminated();
        store.Add(run);
        store.TraceTickHistorySource = (_, _, _, _) => null;
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        var cut = context.Render<TraceLogPane>();

        Assert.Equal("0", cut.Find("[data-pane-content=TraceLog]").GetAttribute("data-row-count"));
        Assert.NotEmpty(cut.FindAll(".empty-state"));
    }

    /// <summary>
    /// In a Recording it borrows the whole recorded range, and in time order marks the last trace event up to the drawn tick. A click on a hit row goes to the statement + the tick of the row.
    /// The Seek Policy places the snapshot (<c>SeekPolicyPaneTests</c>), so only the change of the Focus and the difference in drawing are checked here.
    /// </summary>
    [Fact]
    public async Task TraceLogPane_InRecording_ShouldSupplyTheWholeRange_MarkTheCursor_AndSeekOnRowClick()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 100, to: 102);
        store.OpenedRecording =opened;
        var records = new List<TraceTickRecord> { Record(100, Hit(0)), Record(101, Hit(1)), Record(102, Hit(0)) };
        (ulong From, ulong To)? requested = null;
        source.TraceTickHistorySource = (_, _, _, from, to) =>
        {
            requested = (from, to);
            return History(records, from, to);
        };

        var recordedRun = opened.FindRun(RunId)!;
        recordedRun.AdvanceTick(102, DateTimeOffset.UnixEpoch);
        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: null, null, null, tickSeq: 102);

        var cut = context.Render<TraceLogPane>();
        cut.SelectTimeOrder();

        // The whole recorded range (rows of ticks after the tick of the Focus are shown too). The mark is only on the row of the drawn tick.
        Assert.Equal((100UL, 102UL), requested);
        Assert.Equal(["100", "101", "102"], cut.FindAll("[data-row-kind=hit]").Select(row => row.GetAttribute("data-tick")));
        Assert.Equal(["102"], cut.FindAll("[data-cursor=true]").Select(row => row.GetAttribute("data-tick")));

        // When the time moves elsewhere (Timeline) and the snapshot is placed (the tick of the run moved), the mark moves to that row too.
        await cut.InvokeAsync(() => focus.SeekTo(100));
        recordedRun.AdvanceTick(100, DateTimeOffset.UnixEpoch);
        store.Raise(new ObservationChange(ObservationChangeKind.RecordingSeeked, RunId, RecordingId: RecordingId));
        cut.WaitForAssertion(() => Assert.Equal(["100"], cut.FindAll("[data-cursor=true]").Select(row => row.GetAttribute("data-tick"))), UnitTimeouts.Hang);

        // A hit row = jump to its statement + to the tick of the row.
        cut.Find("[data-row-kind=hit][data-stmt-id='1']").Click();
        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(1, focus.StatementId);
                Assert.Equal(1, focus.FileIndex);
                Assert.Equal(101UL, focus.TickSeq);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>In LIVE too, clicking the time of a row in time order pins to the tick of the row (a time was selected; does not Freeze).</summary>
    [Fact]
    public void TraceLogPane_InLive_ShouldPin_OnTheTimeOfARow_InTimeOrder()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0))]);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();
        cut.SelectTimeOrder();

        cut.Find("[data-row-kind=hit] [data-column=time]").Click();

        Assert.Equal(100UL, focus.TickSeq);
        Assert.Equal(FocusMode.Live, focus.Mode);
        Assert.Equal(0, focus.StatementId);
    }

    /// <summary>
    /// A hit row has 2 click targets. The place part selects only the place (stays latest), and the time and value parts select its statement and the tick of the row (becomes pinned).
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldOnlySelectThePlace_OnThePlacePart_AndPin_OnTheRestOfTheRow()
    {
        using var context = CreateContext(out var store, out var focus);
        store.Add(Run());
        store.TraceTickHistorySource = (_, _, _, _) => History([Record(100, Hit(0))]);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TraceLogPane>();

        // The place part: only jumps to the statement. The position in time stays latest.
        cut.Find("[data-row-kind=hit] [data-row-target=place]").Click();

        Assert.Equal(0, focus.StatementId);
        Assert.Null(focus.TickSeq);

        // The other parts of the row (time and values): pin to the tick of the row.
        cut.Find("[data-row-kind=hit]").Click();

        Assert.Equal(100UL, focus.TickSeq);
        Assert.Equal((FocusMode.Live, (int?)0), (focus.Mode, focus.StatementId));
    }

    /// <summary>The state with an opened Recording that has the same project (recorded range <c>[from, to]</c>), and the stub supplier of its history.</summary>
    private static (OpenedRecordingState Opened, StubRecordingHistorySource Source) OpenedRecording(ulong from, ulong to)
    {
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.MarkTerminated();
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", Map(), ProjectSourceSnapshot.Unknown));
        var summary = new RecordingSummary(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 4242, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, from, to, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);
        var source = new StubRecordingHistorySource();
        return (new OpenedRecordingState(summary, [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), source), source);
    }
}
