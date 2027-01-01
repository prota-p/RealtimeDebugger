using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>Runs Execution Node with a real debuggee: the wrapper inserted by the build makes nodes, and the birth of nodes and the node numbers of hits reach the debugger's record.</summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class ExecutionNodeE2ETests : DebuggerIntegrationTestBase
{
    [Fact]
    public async Task CallOfMethodWithTracepoint_ShouldBecomeANode_AndItsHitsShouldPointAtIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);

        // Tracepoints are only on the callee side (Class1.Add). The caller Main does not become a node, so a call of Add becomes a node without a parent.
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, library, ct);

        // Wait by the Applied Report until it takes effect, then send trace twice (1 trace makes 1 call of Add)
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        IReadOnlyList<TraceHitEntry> hits = [];
        IReadOnlyList<ExecutionNodeEntry> nodes = [];
        var executionNodes = observedProcess.ExecutionNodes;
        await TestWait.UntilAsync(
            () =>
            {
                var records = Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, library.BuildId, 1, ulong.MaxValue)?.Records ?? [];
                hits = [.. records.SelectMany(record => record.Hits())];
                // The nodes are in the table of the run. From the node numbers of the hits, look up enough to follow all the parents
                nodes = executionNodes.CollectWithAncestors(hits.Select(hit => hit.ExecutionNodeId));
                // Wait until 2 calls' worth (2 nodes) arrives
                return hits.Select(hit => hit.ExecutionNodeId).Where(id => id != 0).Distinct().Count() >= 2;
            },
            "hits of two calls of Class1.Add received",
            ct);

        var statements = library.InstrumentationMap.StatementMappings;
        Assert.All(hits, hit =>
        {
            // The node a hit points at is in the record, and has the entry of the method of the hit's statement (same thread, no parent)
            var node = Assert.Single(nodes, candidate => candidate.NodeId == hit.ExecutionNodeId);
            Assert.Equal(
                (library.BuildId, statements[hit.StatementId].ExecutionNodeEntryStatementId, hit.ThreadId, 0L),
                (node.BuildId, node.EntryStatementId, node.ThreadId, node.ParentNodeId));
        });
        // The node number differs for each call (2 calls are 2 nodes; only 2 were sent, so exactly 2)
        Assert.Equal(2, nodes.Select(node => node.NodeId).Distinct().Count());

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>async (state machine): after the await it resumes on another thread, but stays the same node. A method called after the resume becomes a child of that node.</summary>
    [Fact]
    public async Task AsyncMethod_ShouldStayOneNodeAcrossAwait_AndParentTheCallsMadeAfterResume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, library, ct);
        var statements = library.InstrumentationMap.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(library.ProjectRootPath, library.InstrumentationMap.FileMappings[statements[0].FileId].FileRelativePath));
        int StatementAt(string text) => Enumerable.Range(0, statements.Count).First(id => lines[statements[id].Span.StartLine - 1].Contains(text, StringComparison.Ordinal));
        var (afterAwait, addBody) = (StatementAt("return Add(a, b);"), StatementAt("return a + b;"));

        // Wait for a call where a hit after the resume on another thread points at the node born on the calling thread.
        // The call starts after the Applied Report, so the node is born on the calling thread (a call that started before the Tracepoint arrived would become a node at the resume, and the thread it was born on = the thread that resumed)
        static bool IsBornBeforeResume(TraceHitEntry hit, IReadOnlyList<ExecutionNodeEntry> nodes)
            => nodes.Any(node => node.NodeId == hit.ExecutionNodeId && node.ThreadId != hit.ThreadId);
        bool IsAddCalledAfterResume(TraceHitEntry hit, IReadOnlyList<ExecutionNodeEntry> nodes, long asyncNodeId)
            => hit.StatementId == addBody && nodes.Any(node => node.NodeId == hit.ExecutionNodeId && node.ParentNodeId == asyncNodeId);

        var (hits, nodes) = await CollectUntilAsync(
            handle,
            "async",
            observedProcess.RunId,
            library.BuildId,
            revision,
            (hits, nodes) => hits.Any(resumed => resumed.StatementId == afterAwait
                && IsBornBeforeResume(resumed, nodes)
                && hits.Any(hit => IsAddCalledAfterResume(hit, nodes, resumed.ExecutionNodeId))),
            ct);

        // The hit of the statement after the await points at the node of the async method. The entry of the node is the first statement of the state machine, and there is no parent (the caller Main is not a node).
        // The node was born on the calling thread, and the hit after the await is on the resumed thread (the node keeps the same number even when it moves)
        var resumedHit = hits.First(hit => hit.StatementId == afterAwait && IsBornBeforeResume(hit, nodes));
        var asyncNode = Assert.Single(nodes, node => node.NodeId == resumedHit.ExecutionNodeId);
        Assert.Equal((statements[afterAwait].ExecutionNodeEntryStatementId, 0L), (asyncNode.EntryStatementId, asyncNode.ParentNodeId));
        // The statement before the await is also the same node
        Assert.Contains(hits, hit => hit.ExecutionNodeId == asyncNode.NodeId && hit.ThreadId == asyncNode.ThreadId);
        // The Add called after the resume is a child of the async node (the hit in Add points at that child node)
        Assert.Contains(hits, hit => IsAddCalledAfterResume(hit, nodes, asyncNode.NodeId));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>Constructor: the body becomes a node, and the constructor of an object created in it becomes a child node.</summary>
    [Fact]
    public async Task Constructor_ShouldBecomeANode_AndParentTheConstructorsItCalls()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var app = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadApp", ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, app, ct);
        var statements = app.InstrumentationMap.StatementMappings;
        var program = Enumerable.Range(0, app.InstrumentationMap.FileMappings.Count).First(id => app.InstrumentationMap.FileMappings[id].FileRelativePath.EndsWith("Program.cs", StringComparison.Ordinal));
        var lines = File.ReadAllLines(Path.Combine(app.ProjectRootPath, app.InstrumentationMap.FileMappings[program].FileRelativePath));
        IEnumerable<int> StatementsAt(string text) => Enumerable.Range(0, statements.Count)
            .Where(id => statements[id].FileId == program && lines[statements[id].Span.StartLine - 1].Contains(text, StringComparison.Ordinal));
        // "Message = message;" is in 2 ctors. The later one is the ctor of PayloadDetail
        var (outerBody, innerBody) = (StatementsAt("Count = count;").First(), StatementsAt("Message = message;").Last());

        var (hits, nodes) = await CollectUntilAsync(
            handle,
            TestConstants.DebugeeCommands.Trace,
            observedProcess.RunId,
            app.BuildId,
            revision,
            (hits, _) => hits.Any(hit => hit.StatementId == outerBody) && hits.Any(hit => hit.StatementId == innerBody),
            ct);

        var outerNode = Assert.Single(nodes, node => node.NodeId == hits.First(hit => hit.StatementId == outerBody).ExecutionNodeId);
        Assert.Equal(statements[outerBody].ExecutionNodeEntryStatementId, outerNode.EntryStatementId);
        // The ctor of PayloadDetail is called from inside the ctor of InspectPayload (a child of that node)
        var innerHit = hits.First(hit => hit.StatementId == innerBody && hit.ExecutionNodeId > outerNode.NodeId);
        var innerNode = Assert.Single(nodes, node => node.NodeId == innerHit.ExecutionNodeId);
        Assert.Equal(statements[innerBody].ExecutionNodeEntryStatementId, innerNode.EntryStatementId);
        Assert.Contains(nodes, node => node.NodeId == innerNode.ParentNodeId && node.EntryStatementId == outerNode.EntryStatementId);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>
    /// Loop iterations: a hit of a statement in a loop points at an iteration node. The iteration node of an inner loop is a child of the outer iteration node, which is a child of the method node. A hit of a statement outside loops stays on the method node.
    /// The node of a method called from inside a loop is a child of the iteration node of the calling statement.
    /// </summary>
    [Fact]
    public async Task HitsInsideLoops_ShouldPointAtIterationNodes_NestedUnderTheMethodNode()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, library, ct);
        var map = library.InstrumentationMap;
        var statements = map.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(library.ProjectRootPath, map.FileMappings[statements[0].FileId].FileRelativePath));
        string LineOf(int statementId) => lines[statements[statementId].Span.StartLine - 1].Trim();
        int StatementAt(string text) => Enumerable.Range(0, statements.Count).First(id => LineOf(id).Contains(text, StringComparison.Ordinal));
        var (beforeLoops, outerBody, innerBody, afterLoops) = (StatementAt("var sum = 0;"), StatementAt("sum = Add(sum, row);"), StatementAt("sum += column;"), StatementAt("return sum;"));

        // Wait until the last iteration of 1 call (inner iteration 3 of outer iteration 2) and the statement after the loops arrive
        ExecutionNodeEntry? NodeOf(TraceHitEntry hit, IReadOnlyList<ExecutionNodeEntry> nodes) => nodes.FirstOrDefault(node => node.NodeId == hit.ExecutionNodeId);
        var (hits, nodes) = await CollectUntilAsync(
            handle,
            "loop",
            observedProcess.RunId,
            library.BuildId,
            revision,
            (hits, nodes) => hits.Any(hit => hit.StatementId == innerBody && NodeOf(hit, nodes) is { Iteration: 3 } inner
                && nodes.Any(outer => outer.NodeId == inner.ParentNodeId && outer.Iteration == 2
                    && hits.Any(after => after.StatementId == afterLoops && after.ExecutionNodeId == outer.ParentNodeId))),
            ct);

        ExecutionNodeEntry Node(long nodeId) => Assert.Single(nodes, node => node.NodeId == nodeId);
        var lastInnerHit = hits.First(hit => hit.StatementId == innerBody && NodeOf(hit, nodes) is { Iteration: 3 } inner && Node(inner.ParentNodeId).Iteration == 2);
        var innerNode = Node(lastInnerHit.ExecutionNodeId);
        var outerNode = Node(innerNode.ParentNodeId);
        var methodNode = Node(outerNode.ParentNodeId);

        // The position of an iteration node is the head statement of the loop (the condition of the for). The tables of the Map have statement → directly enclosing loop → head statement, parent loop
        var (innerLoop, outerLoop) = (statements[innerBody].LoopId, statements[outerBody].LoopId);
        Assert.Equal((outerLoop, -1), (map.LoopMappings[innerLoop].ParentLoopId, map.LoopMappings[outerLoop].ParentLoopId));
        Assert.Equal(
            (map.LoopMappings[innerLoop].HeadStatementId, map.LoopMappings[outerLoop].HeadStatementId),
            (innerNode.EntryStatementId, outerNode.EntryStatementId));
        Assert.StartsWith("for (var column", LineOf(innerNode.EntryStatementId));
        Assert.StartsWith("for (var row", LineOf(outerNode.EntryStatementId));
        // The method node has no iteration and points at the entry statement (the caller Main is not a node, so there is no parent)
        Assert.Equal(
            (statements[innerBody].ExecutionNodeEntryStatementId, 0L, 0L),
            (methodNode.EntryStatementId, methodNode.Iteration, methodNode.ParentNodeId));

        // Within the same call: the statement of the outer body is on the outer iteration node, and the statements before and after the loops are on the method node
        Assert.Contains(hits, hit => hit.StatementId == outerBody && hit.ExecutionNodeId == outerNode.NodeId);
        Assert.Contains(hits, hit => hit.StatementId == beforeLoops && hit.ExecutionNodeId == methodNode.NodeId);
        Assert.Contains(hits, hit => hit.StatementId == afterLoops && hit.ExecutionNodeId == methodNode.NodeId);
        // The inner loop counts again from 1 for each outer iteration: outer iteration 1 of the same call also has inner iteration nodes from 1.
        // Iteration 4 is the last evaluation of the condition, which decided to exit (the condition statement also has a Tracepoint, so its hit makes the iteration node)
        var firstOuter = Assert.Single(nodes, node => node.ParentNodeId == methodNode.NodeId && node.EntryStatementId == outerNode.EntryStatementId && node.Iteration == 1);
        Assert.Equal(
            [1L, 2L, 3L, 4L],
            nodes.Where(node => node.ParentNodeId == firstOuter.NodeId && node.EntryStatementId == innerNode.EntryStatementId).Select(node => node.Iteration).Order());

        // The node of the Add called from the outer body is a child of that iteration node (1 per iteration). It is not attached directly under the method node
        var addEntry = statements[StatementAt("return a + b;")].ExecutionNodeEntryStatementId;
        Assert.Single(nodes, node => node.EntryStatementId == addEntry && node.ParentNodeId == outerNode.NodeId);
        Assert.Single(nodes, node => node.EntryStatementId == addEntry && node.ParentNodeId == firstOuter.NodeId);
        Assert.DoesNotContain(nodes, node => node.EntryStatementId == addEntry && node.ParentNodeId == methodNode.NodeId);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>A loop in a state machine: the hit of a statement after the await (where it resumed) also points at its iteration node. The parent of the iteration node is the node of the async method. The node of a method called after the resume is also a child of that iteration node.</summary>
    [Fact]
    public async Task HitsInsideALoopWithAwait_ShouldPointAtTheIterationNode_AcrossTheResume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, library, ct);
        var map = library.InstrumentationMap;
        var statements = map.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(library.ProjectRootPath, map.FileMappings[statements[0].FileId].FileRelativePath));
        string LineOf(int statementId) => lines[statements[statementId].Span.StartLine - 1].Trim();
        int StatementAt(string text) => Enumerable.Range(0, statements.Count).First(id => LineOf(id).Contains(text, StringComparison.Ordinal));
        // "await Task.Yield();" is also in AddLaterAsync. The one in the loop is the one that belongs to the same loop as the head statement
        var (afterAwait, afterLoop) = (StatementAt("total = Add(total, step);"), StatementAt("return total;"));
        var beforeAwait = Enumerable.Range(0, statements.Count)
            .Single(id => LineOf(id).Contains("await Task.Yield();", StringComparison.Ordinal) && statements[id].LoopId == statements[afterAwait].LoopId);

        // Wait until the statement after the await of iteration 3 of 1 call and the statement after the loop arrive
        ExecutionNodeEntry? NodeOf(TraceHitEntry hit, IReadOnlyList<ExecutionNodeEntry> nodes) => nodes.FirstOrDefault(node => node.NodeId == hit.ExecutionNodeId);
        var (hits, nodes) = await CollectUntilAsync(
            handle,
            "asyncloop",
            observedProcess.RunId,
            library.BuildId,
            revision,
            (hits, nodes) => hits.Any(hit => hit.StatementId == afterAwait && NodeOf(hit, nodes) is { Iteration: 3 } third
                && hits.Any(after => after.StatementId == afterLoop && after.ExecutionNodeId == third.ParentNodeId)),
            ct);

        var lastHit = hits.First(hit => hit.StatementId == afterAwait && NodeOf(hit, nodes) is { Iteration: 3 } third
            && hits.Any(after => after.StatementId == afterLoop && after.ExecutionNodeId == third.ParentNodeId));
        var iterationNode = Assert.Single(nodes, node => node.NodeId == lastHit.ExecutionNodeId);
        var methodNode = Assert.Single(nodes, node => node.NodeId == iterationNode.ParentNodeId);

        // The position of the iteration node is the head statement of the loop (the condition of the for), and the parent is the node of the async method (the entry statement of the state machine, iteration 0)
        Assert.Equal(map.LoopMappings[statements[afterAwait].LoopId].HeadStatementId, iterationNode.EntryStatementId);
        Assert.StartsWith("for (var step", LineOf(iterationNode.EntryStatementId));
        Assert.Equal((statements[afterAwait].ExecutionNodeEntryStatementId, 0L), (methodNode.EntryStatementId, methodNode.Iteration));
        // The statement before the await (same iteration) is also on the same iteration node. A resume does not pass the head again, so the iterations are only 1 to 4 (4 is the last evaluation, which decided to exit)
        Assert.Contains(hits, hit => hit.StatementId == beforeAwait && hit.ExecutionNodeId == iterationNode.NodeId);
        Assert.Equal(
            [1L, 2L, 3L, 4L],
            nodes.Where(node => node.ParentNodeId == methodNode.NodeId && node.EntryStatementId == iterationNode.EntryStatementId).Select(node => node.Iteration).Order());
        Assert.Empty(map.LoopUnanalyzedEntryStatementIds);
        // The node of the Add called after the await (where it resumed) is a child of that iteration node
        var addEntry = statements[StatementAt("return a + b;")].ExecutionNodeEntryStatementId;
        Assert.Single(nodes, node => node.EntryStatementId == addEntry && node.ParentNodeId == iterationNode.NodeId);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>An iterator driven by foreach: its node is made where it was first advanced (the head statement of iteration 1), but its parent is the method node, not the iteration 1 node of the driving side. The yield hits of later iterations also appear under that node.</summary>
    [Fact]
    public async Task IteratorDrivenByForeach_ShouldHangBesideTheIterationNodes_NotUnderTheFirstOne()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, "WorkloadLibrary", ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, library, ct);
        var map = library.InstrumentationMap;
        var statements = map.StatementMappings;
        var lines = File.ReadAllLines(Path.Combine(library.ProjectRootPath, map.FileMappings[statements[0].FileId].FileRelativePath));
        string LineOf(int statementId) => lines[statements[statementId].Span.StartLine - 1].Trim();
        int StatementAt(string text) => Enumerable.Range(0, statements.Count).First(id => LineOf(id).Contains(text, StringComparison.Ordinal));
        var (body, afterLoop, yielded) = (StatementAt("picked = Add(picked, value);"), StatementAt("return picked;"), StatementAt("yield return number;"));

        // Wait until the body statement of iteration 3 of 1 call and the statement after the loop arrive
        ExecutionNodeEntry? NodeOf(TraceHitEntry hit, IReadOnlyList<ExecutionNodeEntry> nodes) => nodes.FirstOrDefault(node => node.NodeId == hit.ExecutionNodeId);
        bool IsThirdBodyOfAFinishedCall(TraceHitEntry hit, IReadOnlyList<TraceHitEntry> hits, IReadOnlyList<ExecutionNodeEntry> nodes) =>
            hit.StatementId == body && NodeOf(hit, nodes) is { Iteration: 3 } third
            && hits.Any(after => after.StatementId == afterLoop && after.ExecutionNodeId == third.ParentNodeId);
        var (hits, nodes) = await CollectUntilAsync(
            handle,
            "iteratorloop",
            observedProcess.RunId,
            library.BuildId,
            revision,
            (hits, nodes) => hits.Any(hit => IsThirdBodyOfAFinishedCall(hit, hits, nodes)),
            ct);

        var lastHit = hits.First(hit => IsThirdBodyOfAFinishedCall(hit, hits, nodes));
        var methodNode = Assert.Single(nodes, node => node.NodeId == NodeOf(lastHit, nodes)!.Value.ParentNodeId);
        Assert.Equal((statements[body].ExecutionNodeEntryStatementId, 0L), (methodNode.EntryStatementId, methodNode.Iteration));

        // There is 1 iterator node directly under the method node of the driving side (a sibling of the iteration nodes). There is none under the iteration nodes of the driving side
        var iteratorEntry = statements[yielded].ExecutionNodeEntryStatementId;
        var iteratorNode = Assert.Single(nodes, node => node.EntryStatementId == iteratorEntry && node.Iteration == 0 && node.ParentNodeId == methodNode.NodeId);
        var head = map.LoopMappings[statements[body].LoopId].HeadStatementId;
        var iterationNodeIds = nodes.Where(node => node.ParentNodeId == methodNode.NodeId && node.EntryStatementId == head).Select(node => node.NodeId).ToHashSet();
        Assert.DoesNotContain(nodes, node => node.EntryStatementId == iteratorEntry && iterationNodeIds.Contains(node.ParentNodeId));
        // The yield hits, in whichever iteration they resumed, point at the iteration nodes in the iterator node (iterations 1 to 3)
        Assert.Equal(
            [1L, 2L, 3L],
            hits.Where(hit => hit.StatementId == yielded).Select(hit => NodeOf(hit, nodes)!.Value)
                .Where(node => node.ParentNodeId == iteratorNode.NodeId).Select(node => node.Iteration).Order());
        // The node of the Add called from the body statement is a child of that iteration node
        var addEntry = statements[StatementAt("return a + b;")].ExecutionNodeEntryStatementId;
        Assert.Single(nodes, node => node.EntryStatementId == addEntry && node.ParentNodeId == lastHit.ExecutionNodeId);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>Waits by the Applied Report until the placed revision (<paramref name="revision"/>) has taken effect, then sends <paramref name="command"/> only once, and waits until the hits and nodes of that one time are complete.</summary>
    /// <remarks>Every command finishes its call (including async continuations) before reading the next input, so all hits of one time belong to that one call.</remarks>
    private async Task<(IReadOnlyList<TraceHitEntry> Hits, IReadOnlyList<ExecutionNodeEntry> Nodes)> CollectUntilAsync(
        DebuggeeProcessHandle handle,
        string command,
        Guid runId,
        Guid buildId,
        long revision,
        Func<IReadOnlyList<TraceHitEntry>, IReadOnlyList<ExecutionNodeEntry>, bool> enough,
        CancellationToken ct)
    {
        var observedProcess = Fixture.Client.GetProcesses().Single(process => process.RunId == runId);
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(command);
        IReadOnlyList<TraceHitEntry> hits = [];
        IReadOnlyList<ExecutionNodeEntry> nodes = [];
        var executionNodes = observedProcess.ExecutionNodes;
        await TestWait.UntilAsync(
            () =>
            {
                var records = Fixture.Client.CaptureTraceTickHistory(runId, buildId, 1, ulong.MaxValue)?.Records ?? [];
                hits = [.. records.SelectMany(record => record.Hits())];
                // The nodes are in the table of the run. From the node numbers of the hits, look up enough to follow all the parents
                nodes = executionNodes.CollectWithAncestors(hits.Select(hit => hit.ExecutionNodeId));
                return enough(hits, nodes);
            },
            $"hits of the '{command}' command received",
            ct);

        return (hits, nodes);
    }
}
