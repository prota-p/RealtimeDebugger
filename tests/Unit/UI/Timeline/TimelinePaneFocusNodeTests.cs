using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Timeline;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Timeline;

/// <summary>Locks in that the timeline shows the node of the Focus (a span band) and the hit of the Focus (a cursor mark), with a stub store and the real renderer (bUnit).</summary>
public sealed class TimelinePaneFocusNodeTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// If the Focus has a node, shows its span (the first and last ticks of the trace events under it, descendants included) as a band in the lower track. If the Focus has a hit, marks the cursor (no band).
    /// If it has neither, shows neither.
    /// </summary>
    [Fact]
    public void TimelinePane_ShouldDrawTheFocusNodeSpan_AndMarkTheFocusHit()
    {
        using var context = CreateContext(out var store, out var focus);
        Supply(store);
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        var cut = context.Render<TimelinePane>();

        var pane = cut.Find("[data-pane-content=Timeline]");
        Assert.Null(pane.GetAttribute("data-focus-node"));
        Assert.Empty(cut.FindAll("[data-focus-node-span]"));
        Assert.Empty(cut.FindAll("[data-focus-hit-mark]"));

        // Under node 1: the hit directly under it (tick 20) and the hit of its child, iteration 2 (tick 60). The hit of tick 80 belongs to no node.
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 1);
        cut.WaitForAssertion(
            () =>
            {
                var selected = cut.Find("[data-pane-content=Timeline]");
                Assert.Equal(("1", "20", "60"), (selected.GetAttribute("data-focus-node"), selected.GetAttribute("data-focus-node-from"), selected.GetAttribute("data-focus-node-to")));
                Assert.Single(cut.FindAll("[data-focus-node-span]"));
                Assert.Null(selected.GetAttribute("data-focus-hit"));
                Assert.Empty(cut.FindAll("[data-focus-hit-mark]"));
            },
            UnitTimeouts.Hang);

        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 60, TraceEventNumbering.SeqOf(60, 0));
        cut.WaitForAssertion(
            () =>
            {
                var selected = cut.Find("[data-pane-content=Timeline]");
                Assert.Equal("true", selected.GetAttribute("data-focus-hit"));
                Assert.Single(cut.FindAll("[data-focus-hit-mark]"));
                Assert.Null(selected.GetAttribute("data-focus-node"));
                Assert.Empty(cut.FindAll("[data-focus-node-span]"));
            },
            UnitTimeouts.Hang);
    }

    /// <summary>A run (tick 100), a node table (1 = method, 2 = an iteration under 1), a window (hits at tick 20 with node 1, tick 60 with node 2, tick 80 without a node), and the window of Layer 1.</summary>
    private static void Supply(StubObservationState store)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: "src/App",
            files: [InstrumentationMapFactory.File("Worker.cs", methods: [InstrumentationMapFactory.Method("Work", 0)])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, startLine: 8)]);
        var run = new RunState(RunId, new RunSummary(4242, "App.exe", "DEV-01", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(100, DateTimeOffset.UnixEpoch.AddSeconds(10));
        store.Add(run);
        store.ExecutionNodes = ExecutionNodeTable.Restore([new ExecutionNodeEntry(BuildId, 1, 0, 0, 1), new ExecutionNodeEntry(BuildId, 2, 1, 1, 1, Iteration: 1)]);
        TraceTickRecord[] records = [Record(20, Hit(0, node: 1)), Record(60, Hit(1, node: 2)), Record(80, Hit(0, node: 0))];
        store.TraceTickHistorySource = (_, _, from, to) =>
            new TraceTickHistory(from, to, [.. records.Where(record => record.TickSeq >= from && record.TickSeq <= to)], retainedFromTickSeq: 0, latestObservedTickSeq: to);
        store.ActivityTickHistorySource = (_, _, from, to) =>
            new ActivityTickHistory(from, to, [new ActivityDiff(20, DateTimeOffset.UnixEpoch, [0b11])], retainedFromTickSeq: 0, latestObservedTickSeq: to);
    }

    private static TraceTickRecord Record(ulong tickSeq, params TraceHitEntry[] hits) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, hits), []);

    private static TraceHitEntry Hit(int statementId, long node) =>
        new(BuildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [], node);

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        // The container (TimelineViewport) goes to load a JS module. bUnit does not run JS, so it is let through.
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
