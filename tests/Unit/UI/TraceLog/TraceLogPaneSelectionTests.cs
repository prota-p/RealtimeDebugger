using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.TraceLog;

/// <summary>
/// Locks in selecting the hit of the Focus and the node of the Focus from Trace Log rows with a stub store and the real renderer (bUnit).
/// Window: hits of statement 0 (method node 1) and statement 1 (iteration node 2) at tick 100, and a hit of statement 1 (iteration node 2) at tick 101. The tick of the run is 101.
/// </summary>
public sealed class TraceLogPaneSelectionTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// Clicking a hit row in the tree (the time and value parts) selects that hit: the place is its statement, the tick is pinned to the tick of the row, and the hit of the Focus is its trace event number.
    /// The row gets the selected mark, and "now here" in the tree becomes that row (the cursor mark does not appear in other rows).
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldSelectTheHit_OnTheHitRow_InTheTree()
    {
        using var context = CreateContext(out var store, out var focus);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        Assert.Empty(cut.FindAll(".trace-row[data-selected=true]"));
        Assert.Single(cut.FindAll(".trace-row[data-cursor=true]"));

        cut.Find("[data-row-kind=hit][data-tick='100'][data-stmt-id='1']").Click();

        Assert.Equal(((ulong?)TraceEventNumbering.SeqOf(100, 1), (ulong?)100, (int?)1, (int?)0), (focus.HitSeq, focus.TickSeq, focus.StatementId, focus.FileIndex));
        cut.WaitForAssertion(
            () =>
            {
                var selected = Assert.Single(cut.FindAll(".trace-row[data-selected=true]"));
                Assert.Equal(("hit", "100", "1"), (selected.GetAttribute("data-row-kind"), selected.GetAttribute("data-tick"), selected.GetAttribute("data-stmt-id")));
                Assert.Equal("true", Assert.Single(cut.FindAll(".trace-row[data-cursor=true]")).GetAttribute("data-selected"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// Clicking a node row (other than ▸) selects that node: for an iteration node the place is the head statement of the loop, for a method node the place is that method. The position in time does not change (stays latest). ▸ only opens / closes and does not select the node.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldSelectTheNode_OnTheNodeRow_AndKeepFollowing()
    {
        using var context = CreateContext(out var store, out var focus);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();

        cut.Find(".trace-row[data-node-id='2']").Click();

        Assert.Equal(((long?)2, (int?)0, (int?)null, (int?)1), (focus.ExecutionNodeId, focus.FileIndex, focus.MethodIndex, focus.StatementId));
        Assert.False(focus.IsPinned);
        cut.WaitForAssertion(
            () => Assert.Equal(["2"], cut.FindAll(".trace-row[data-selected=true]").Select(row => row.GetAttribute("data-node-id"))),
            UnitTimeouts.Hang);

        cut.Find(".trace-row[data-node-id='1']").Click();

        Assert.Equal(((long?)1, (int?)0, (int?)null), (focus.ExecutionNodeId, focus.MethodIndex, focus.StatementId));
        cut.WaitForAssertion(
            () => Assert.Equal(["1"], cut.FindAll(".trace-row[data-selected=true]").Select(row => row.GetAttribute("data-node-id"))),
            UnitTimeouts.Hang);

        cut.Find("[data-node-id='2'] [data-row-action=toggle-node]").Click();
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("[data-node-id='2']").GetAttribute("data-closed")), UnitTimeouts.Hang);
        Assert.Equal((long?)1, focus.ExecutionNodeId);
    }

    /// <summary>Even in a hit row, the line number part selects only the place (the hit is not selected, and it stays latest).</summary>
    [Fact]
    public void TraceLogPane_ShouldNotSelectTheHit_OnThePlacePart()
    {
        using var context = CreateContext(out var store, out var focus);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();

        cut.Find("[data-row-kind=hit][data-tick='100'][data-stmt-id='1'] [data-row-target=place]").Click();

        Assert.Equal(((int?)1, (ulong?)null, (ulong?)null), (focus.StatementId, focus.HitSeq, focus.TickSeq));
    }

    /// <summary>In time order too, clicking a hit row selects that hit, and the row gets the selected mark and becomes "now here" (before that, the last trace event is).</summary>
    [Fact]
    public void TraceLogPane_ShouldSelectTheHit_OnTheHitRow_InTimeOrder()
    {
        using var context = CreateContext(out var store, out var focus);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        cut.SelectTimeOrder();
        Assert.Equal("101", Assert.Single(cut.FindAll(".trace-row[data-cursor=true]")).GetAttribute("data-tick"));

        // Not the last hit of the run nor the only one of its tick: the hit of statement 0 at tick 100.
        cut.Find("[data-row-kind=hit][data-tick='100'][data-stmt-id='0']").Click();

        Assert.Equal(((ulong?)TraceEventNumbering.SeqOf(100, 0), (ulong?)100, (int?)0), (focus.HitSeq, focus.TickSeq, focus.StatementId));
        cut.WaitForAssertion(
            () =>
            {
                var selected = Assert.Single(cut.FindAll(".trace-row[data-selected=true]"));
                Assert.Equal(("hit", "100", "0"), (selected.GetAttribute("data-row-kind"), selected.GetAttribute("data-tick"), selected.GetAttribute("data-stmt-id")));
                Assert.Equal("true", Assert.Single(cut.FindAll(".trace-row[data-cursor=true]")).GetAttribute("data-selected"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// The way back to the latest is not shown while viewing the latest at the end. Selecting a hit, which pins time, shows it at the bottom right, and clicking it releases the pin (returns to the latest) and it disappears.
    /// </summary>
    [Fact]
    public void TraceLogPane_ShouldOfferLatest_OnlyWhilePinned_AndUnpinOnClick()
    {
        using var context = CreateContext(out var store, out var focus);
        Supply(store);
        focus.SelectRun(RunId, BuildId, fileIndex: null);
        var cut = context.Render<TraceLogPane>();
        Assert.Empty(cut.FindAll("[data-trace-log-action=latest]"));

        cut.Find("[data-row-kind=hit][data-tick='100'][data-stmt-id='1']").Click();
        cut.WaitForAssertion(() => Assert.Equal("↓ Latest", cut.Find("[data-trace-log-action=latest]").TextContent.Trim()), UnitTimeouts.Hang);
        Assert.Equal("ordinary", cut.Find("[data-trace-log-action=latest]").GetAttribute("data-way-back"));

        cut.Find("[data-trace-log-action=latest]").Click();

        Assert.False(focus.IsPinned);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-trace-log-action=latest]")), UnitTimeouts.Hang);
    }

    private static void Supply(StubObservationState store)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs", methods: [InstrumentationMapFactory.Method("Work", 0)])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 8)]);
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(101, DateTimeOffset.UnixEpoch.AddSeconds(10));
        store.Add(run);
        store.ExecutionNodes = ExecutionNodeTable.Restore([new ExecutionNodeEntry(BuildId, 1, 0, 0, 1), new ExecutionNodeEntry(BuildId, 2, 1, 1, 1, Iteration: 1)]);
        TraceTickRecord[] records = [Record(100, Hit(0, node: 1), Hit(1, node: 2)), Record(101, Hit(1, node: 2))];
        store.TraceTickHistorySource = (_, _, from, to) => new TraceTickHistory(from, to, records, retainedFromTickSeq: 0, latestObservedTickSeq: to);
    }

    private static TraceTickRecord Record(ulong tickSeq, params TraceHitEntry[] hits) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, hits), []);

    private static TraceHitEntry Hit(int statementId, long node) =>
        new(BuildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [new VariableNode("x", "System.Int32", "1", VariableKind.Primitive, [])], node);

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        // Scrolling to follow the end exists only in a browser. A no-op is fine in bUnit.
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<RealtimeDebugger.UI.Eventing.IBackgroundRunner, InlineBackgroundRunner>();
        context.Services.AddSingleton<TimeProvider>(new RealtimeDebugger.Tests.Fixtures.ManualTimeProvider());
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
