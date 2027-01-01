using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// Locks in the rule for the node and hit of the Focus (an invisible pane) with a stub store and the real renderer (bUnit).
/// Runs "notification that the store changed → return to the renderer → judge → rewrite the Focus" end to end. The judgment itself belongs to <c>FocusNodePolicyTests</c>.
/// </summary>
public sealed class FocusNodePolicyPaneTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// The node of the Focus is not released while a trace event under it is in the window (even if the window advances, as long as one trace event under it remains). Once all have left, the node is released. The place and the position in time do not change.
    /// </summary>
    [Fact]
    public void StoreChanged_ShouldReleaseTheNode_OnlyAfterAllItsEventsLeftTheWindow()
    {
        using var context = CreateContext(out var store, out var focus);
        var window = Window(store);
        window.AddRange([Record(10, Hit(0, node: 1)), Record(20, Hit(1, node: 2))]);
        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 1);
        var changes = 0;
        focus.Changed += () => changes++;
        var cut = context.Render<FocusNodePolicyPane>();

        // Even when the trace event directly under it (tick 10) leaves, the trace event of child node 2 (tick 20) remains.
        window.RemoveAt(0);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        Assert.Equal(((long?)1, 0), (focus.ExecutionNodeId, changes));

        window.Clear();
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));

        cut.WaitForAssertion(() => Assert.Null(focus.ExecutionNodeId), UnitTimeouts.Hang);
        Assert.Equal((1, (int?)0, (ulong?)null), (changes, focus.MethodIndex, focus.TickSeq));
    }

    /// <summary>When the record of the hit of the Focus leaves the window, the hit is released (the place and the pinned tick do not change). It is not released while the record is there.</summary>
    [Fact]
    public void StoreChanged_ShouldReleaseTheHit_WhenItsRecordLeftTheWindow()
    {
        using var context = CreateContext(out var store, out var focus);
        var window = Window(store);
        window.AddRange([Record(10, Hit(0), Hit(1)), Record(20, Hit(1))]);
        var hitSeq = TraceEventNumbering.SeqOf(10, 1);
        focus.SelectHit(RunId, BuildId, fileIndex: 0, statementId: 1, tickSeq: 10, hitSeq);
        var cut = context.Render<FocusNodePolicyPane>();

        window.RemoveAt(1);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        Assert.Equal(hitSeq, focus.HitSeq);

        window.RemoveAt(0);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));

        cut.WaitForAssertion(() => Assert.Null(focus.HitSeq), UnitTimeouts.Hang);
        Assert.Equal(((int?)1, (ulong?)10), (focus.StatementId, focus.TickSeq));
    }

    /// <summary>Also checked when the Focus changes (a node carried over across read sources is released if it is not in the destination's window).</summary>
    [Fact]
    public void FocusChanged_ShouldReleaseANodeThatIsNotInTheWindow()
    {
        using var context = CreateContext(out var store, out var focus);
        Window(store).Add(Record(10, Hit(0, node: 1)));
        var cut = context.Render<FocusNodePolicyPane>();

        focus.SelectExecutionNode(RunId, BuildId, fileIndex: 0, methodIndex: 0, statementId: null, nodeId: 8);

        cut.WaitForAssertion(() => Assert.Null(focus.ExecutionNodeId), UnitTimeouts.Hang);
        Assert.Equal((int?)0, focus.MethodIndex);
    }

    /// <summary>Places a run (tick 30), and plugs in the node table (1 = method, 2 = iteration under 1) and a rewritable window.</summary>
    private static List<TraceTickRecord> Window(StubObservationState store)
    {
        var map = InstrumentationMapFactory.Map(
            buildId: BuildId,
            files: [InstrumentationMapFactory.File("Worker.cs", methods: [InstrumentationMapFactory.Method("Work", 0)])],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 4), InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 8)]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        run.AdvanceTick(30, DateTimeOffset.UnixEpoch);
        store.Add(run);
        store.ExecutionNodes = ExecutionNodeTable.Restore([new ExecutionNodeEntry(BuildId, 1, 0, 0, 1), new ExecutionNodeEntry(BuildId, 2, 1, 1, 1, Iteration: 1)]);

        var window = new List<TraceTickRecord>();
        store.TraceTickHistorySource = (_, _, from, to) =>
            new TraceTickHistory(from, to, [.. window.Where(record => record.TickSeq >= from && record.TickSeq <= to)], retainedFromTickSeq: 0, latestObservedTickSeq: to);
        return window;
    }

    private static TraceTickRecord Record(ulong tickSeq, params TraceHitEntry[] hits) =>
        new(tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100), TraceEventNumbering.Numbered(tickSeq, hits), []);

    private static TraceHitEntry Hit(int statementId, long node = 0) =>
        new(BuildId, statementId, ThreadId: 1, DateTimeOffset.UnixEpoch, [], node);

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
