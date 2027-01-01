using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>Runs wait events and Execution Node with a real debuggee: a method with only a WaitPoint also becomes a node, and wait events and held threads point at the node.</summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class WaitPointExecutionNodeE2ETests : DebuggerIntegrationTestBase
{
    /// <summary>
    /// A method with only a finite WaitPoint also becomes a node: the wait event points at that node (the iteration node if in a loop), and the node of a method with a Tracepoint called from there is attached under it.
    /// </summary>
    [Fact]
    public async Task MethodWithOnlyAFiniteWaitPoint_ShouldBecomeANode_AndParentTheCallsItMakes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);
        var map = library.InstrumentationMap;
        var statements = map.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(library.ProjectRootPath, map.FileMappings[statements[0].FileId].FileRelativePath));
        int StatementAt(string text) => Enumerable.Range(0, statements.Count).First(id => lines[statements[id].Span.StartLine - 1].Contains(text, StringComparison.Ordinal));
        var (waitAt, addBody) = (StatementAt("sum = Add(sum, row);"), StatementAt("return a + b;"));

        // The method with the loops has only a wait (on the body statement of the outer loop). The Tracepoint is only on Add, which is called from there
        var acceptance = await Fixture.Client.PutObservationSetAsync(
            Default(
                Unanchored(library.ProjectStableKey, waitAt) with { Trace = null, Wait = TimeSpan.FromMilliseconds(1) },
                Unanchored(library.ProjectStableKey, addBody)),
            ct);
        Assert.True(acceptance.IsAccepted);

        // Wait for a call where the Add node is attached under the node of the wait (an iteration node)
        static ExecutionNodeEntry? NodeOf(long nodeId, IReadOnlyList<ExecutionNodeEntry> nodes) => nodes.FirstOrDefault(node => node.NodeId == nodeId);
        bool IsAddCalledFrom(TraceHitEntry hit, TraceEventEntry wait, IReadOnlyList<ExecutionNodeEntry> nodes)
            => hit.StatementId == addBody && wait.ExecutionNodeId != 0 && NodeOf(hit.ExecutionNodeId, nodes)?.ParentNodeId == wait.ExecutionNodeId;
        var (hits, waits, nodes) = await CollectWithWaitsUntilAsync(
            handle,
            "loop",
            observedProcess.RunId,
            library.BuildId,
            acceptance.Revision,
            (hits, waits, nodes) => waits.OfType<WaitEndEntry>().Any(wait => wait.StatementId == waitAt && hits.Any(hit => IsAddCalledFrom(hit, wait, nodes))),
            ct);

        // The end of the wait also points at the same iteration node as the start
        var waited = waits.OfType<WaitEndEntry>().First(wait => wait.StatementId == waitAt && hits.Any(hit => IsAddCalledFrom(hit, wait, nodes)));

        // The wait points at the iteration node of the outer loop. The parent is the node of the method with only the wait (the caller Main is not a node, so that has no parent)
        var iterationNode = Assert.Single(nodes, node => node.NodeId == waited.ExecutionNodeId);
        Assert.Equal((map.LoopMappings[statements[waitAt].LoopId].HeadStatementId, waited.ThreadId), (iterationNode.EntryStatementId, iterationNode.ThreadId));
        Assert.True(iterationNode.Iteration >= 1);
        var methodNode = Assert.Single(nodes, node => node.NodeId == iterationNode.ParentNodeId);
        Assert.Equal((statements[waitAt].ExecutionNodeEntryStatementId, 0L, 0L), (methodNode.EntryStatementId, methodNode.Iteration, methodNode.ParentNodeId));

        // The node of the Add called from that iteration is a child of the iteration node
        var addHit = hits.First(hit => IsAddCalledFrom(hit, waited, nodes));
        Assert.Equal(statements[addBody].ExecutionNodeEntryStatementId, NodeOf(addHit.ExecutionNodeId, nodes)!.Value.EntryStatementId);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>
    /// An indefinite WaitPoint: the start of the wait, the held thread, and the end of the wait point at the same node. It is the node of a method with only a wait, and arrives even without a single hit.
    /// </summary>
    [Fact]
    public async Task IndefiniteStop_ShouldPointAtTheSameNode_InStartHeldAndEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);
        var statements = library.InstrumentationMap.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(library.ProjectRootPath, library.InstrumentationMap.FileMappings[statements[0].FileId].FileRelativePath));
        var addBody = Enumerable.Range(0, statements.Count).First(id => lines[statements[id].Span.StartLine - 1].Contains("return a + b;", StringComparison.Ordinal));

        var acceptance = await Fixture.Client.PutObservationSetAsync(
            Default(Unanchored(library.ProjectStableKey, addBody) with { Trace = null, Wait = Timeout.InfiniteTimeSpan }),
            ct);
        Assert.True(acceptance.IsAccepted);

        IReadOnlyList<TraceEventEntry> WaitEvents()
            => [.. (Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, library.BuildId, 1, ulong.MaxValue)?.Records ?? []).SelectMany(record => record.Waits())];
        // Wait by the Applied Report until it takes effect, then send trace only once (trace calls Add once, and is held there)
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, acceptance.Revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        await TestWait.UntilAsync(() => library.Held.ContainsKey(addBody), "the thread stopped at the indefinite WaitPoint", ct);

        // The held thread has the node from when it was held. The node is the call of Add, and the event of being held points at the same node
        var heldThread = Assert.Single(library.Held[addBody].Threads);
        var node = Assert.Single(observedProcess.ExecutionNodes.CollectWithAncestors([heldThread.ExecutionNodeId]));
        Assert.Equal(
            (library.BuildId, statements[addBody].ExecutionNodeEntryStatementId, heldThread.ThreadId, 0L),
            (node.BuildId, node.EntryStatementId, node.ThreadId, node.ParentNodeId));
        var enter = Assert.Single(WaitEvents(), wait => wait is WaitStartEntry);
        Assert.Equal((addBody, heldThread.ThreadId, heldThread.ExecutionNodeId), (enter.StatementId, enter.ThreadId, enter.ExecutionNodeId));

        // On release, the release event also points at the same node
        Assert.True((await Fixture.Client.PutObservationSetAsync(Default(), ct)).IsAccepted);
        var release = await TestWait.UntilAsync(
            () => WaitEvents().FirstOrDefault(wait => wait is WaitEndEntry),
            wait => wait is WaitEndEntry,
            "the wait end event received",
            ct);
        Assert.Equal((addBody, heldThread.ThreadId, heldThread.ExecutionNodeId), (release.StatementId, release.ThreadId, release.ExecutionNodeId));
        Assert.Empty(library.Held);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>Waits by the Applied Report until the placed revision (<paramref name="revision"/>) has taken effect, then sends <paramref name="command"/> only once, and waits until the hits, waits and nodes of that one time are complete.</summary>
    private async Task<(IReadOnlyList<TraceHitEntry> Hits, IReadOnlyList<TraceEventEntry> Waits, IReadOnlyList<ExecutionNodeEntry> Nodes)> CollectWithWaitsUntilAsync(
        DebuggeeProcessHandle handle,
        string command,
        Guid runId,
        Guid buildId,
        long revision,
        Func<IReadOnlyList<TraceHitEntry>, IReadOnlyList<TraceEventEntry>, IReadOnlyList<ExecutionNodeEntry>, bool> enough,
        CancellationToken ct)
    {
        var observedProcess = Fixture.Client.GetProcesses().Single(process => process.RunId == runId);
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(command);
        IReadOnlyList<TraceHitEntry> hits = [];
        IReadOnlyList<TraceEventEntry> waits = [];
        IReadOnlyList<ExecutionNodeEntry> nodes = [];
        var executionNodes = observedProcess.ExecutionNodes;
        await TestWait.UntilAsync(
            () =>
            {
                var records = Fixture.Client.CaptureTraceTickHistory(runId, buildId, 1, ulong.MaxValue)?.Records ?? [];
                hits = [.. records.SelectMany(record => record.Hits())];
                waits = [.. records.SelectMany(record => record.Waits())];
                nodes = executionNodes.CollectWithAncestors([.. hits.Select(hit => hit.ExecutionNodeId), .. waits.Select(wait => wait.ExecutionNodeId)]);
                return enough(hits, waits, nodes);
            },
            $"hits and waits of the '{command}' command received",
            ct);

        return (hits, waits, nodes);
    }
}
