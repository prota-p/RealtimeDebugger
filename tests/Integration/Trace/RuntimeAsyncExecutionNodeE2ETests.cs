using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>
/// In an app with runtime async (async that makes no state machine) (RuntimeAsyncApp), Execution Nodes also form the same tree as with state machines:
/// 1 node per call across suspensions and resumes, not attached under concurrent calls or under nodes of a previous round.
/// </summary>
/// <remarks>
/// Calls are told apart by the argument tag (with the round number). No Tracepoint is placed on Middle (with a level that makes no node in between, 3 levels suspend together at the suspension of Inner).
/// Only rounds that have a node at the entry of the round (RoundAsync) are checked (a round that started before the Tracepoint arrived gets nodes from midway).
/// </remarks>
[Collection(DebuggeeIntegrationCollections.D)]
[Trait("Category", "Integration")]
public sealed class RuntimeAsyncExecutionNodeE2ETests : DebuggerIntegrationTestBase
{
    [Fact]
    public async Task ConcurrentCallsAcrossSuspensions_ShouldMakeTheSameTreeAsStateMachines()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.RuntimeAsyncAppProjectPath);
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var app = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, TestConstants.RuntimeAsyncAppProjectName, ct);
        // The library is registered when it is first used (this round, without Tracepoints, makes no nodes)
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        var library = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, TestConstants.StateMachineAsyncLibraryProjectName, ct);
        var projects = new[] { app, library };

        var rows = projects
            .SelectMany(project => Enumerable.Range(0, project.InstrumentationMap!.StatementMappings.Count)
                .Where(id => project.StatementStarts.KeyOf(id) == id && MethodOf(project, id) != "Middle")
                .Select(id => Unanchored(project.ProjectStableKey, id)))
            .ToArray();
        var acceptance = await Fixture.Client.PutObservationSetAsync(Default(rows), ct);
        Assert.True(acceptance.IsAccepted);

        // End of a round: the last statement of each call (Console.WriteLine) was reached with the tag of that round
        var lastStatements = new[] { ("Outer", 'a'), ("Outer", 'b'), ("Split", 's'), ("Mixed", 'm'), ("Catching", 'e') }
            .Select(last => (StatementAt(app, "Calls.cs", $"Console.WriteLine($\"{last.Item1}:"), last.Item2))
            .ToArray();
        var roundStart = StatementAt(app, "Calls.cs", "var tags = ");
        var (hits, nodes, round) = await CollectAWholeRoundAsync(handle, observedProcess, acceptance.Revision, projects, app.BuildId, roundStart, lastStatements, ct);
        var byId = nodes.ToDictionary(node => node.NodeId);
        var roundNode = hits.First(hit => hit.Hit.BuildId == app.BuildId && MethodOf(app, hit.Hit.StatementId) == "RoundAsync" && hit.Round == round).Hit.ExecutionNodeId;
        var roundHits = hits.Where(hit => hit.Tag is { } tag && tag[1..] == round.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();

        // There are no hits without a node, and the node of a hit is the node of its own method (iteration nodes are under it)
        Assert.All(roundHits, hit => Assert.True(hit.Hit.ExecutionNodeId != 0, $"no node: {hit.Method} {hit.Tag} statement {hit.Hit.StatementId} thread {hit.Hit.ThreadId}"));
        Assert.All(roundHits, hit => Assert.Equal(hit.Method, MethodOfNode(MethodNodeOf(hit.Hit.ExecutionNodeId))));

        // The sequence of ancestor methods (iteration nodes are skipped). Every call is under the RoundAsync node of this round
        var expected = new Dictionary<(char Kind, string Method), string[]>
        {
            [('a', "Outer")] = ["RoundAsync", "Outer"],
            [('a', "Inner")] = ["RoundAsync", "Outer", "Inner"],
            [('a', "Twice")] = ["RoundAsync", "Outer", "Twice"],
            [('b', "Inner")] = ["RoundAsync", "Outer", "Inner"],
            [('s', "Split")] = ["RoundAsync", "Split"],
            [('s', "Inner")] = ["RoundAsync", "Split", "Inner"],
            [('m', "Mixed")] = ["RoundAsync", "Mixed"],
            [('m', "CallBackAsync")] = ["RoundAsync", "Mixed", "CallBackAsync"],
            [('m', "Leaf")] = ["RoundAsync", "Mixed", "CallBackAsync", "Leaf"],
            [('e', "Catching")] = ["RoundAsync", "Catching"],
            [('e', "Faulty")] = ["RoundAsync", "Catching", "Faulty"],
            [('e', "Twice")] = ["RoundAsync", "Catching", "Twice"],
        };
        foreach (var ((kind, method), chain) in expected)
        {
            var matching = roundHits.Where(hit => hit.Tag![0] == kind && hit.Method == method).ToList();
            Assert.NotEmpty(matching);
            Assert.All(matching, hit =>
            {
                var ancestors = MethodChain(hit.Hit.ExecutionNodeId);
                Assert.Equal(chain, ancestors.Select(node => MethodOfNode(node)).SkipWhile(name => name != "RoundAsync"));
                Assert.Equal(roundNode, ancestors.First(node => MethodOfNode(node) == "RoundAsync").NodeId);
            });
        }

        // Nodes are per call: they are attached only as ancestors of hits with the same tag (the Inner of the concurrent a and b are each under their own Outer)
        var tagsOfNode = roundHits.GroupBy(hit => MethodNodeOf(hit.Hit.ExecutionNodeId).NodeId).ToDictionary(group => group.Key, group => group.Select(hit => hit.Tag).ToHashSet());
        Assert.All(roundHits, hit => Assert.All(
            MethodChain(hit.Hit.ExecutionNodeId).Where(node => tagsOfNode.ContainsKey(node.NodeId)),
            node => Assert.Equal(hit.Tag, Assert.Single(tagsOfNode[node.NodeId]))));

        // The statement in the loop after the suspension points at the iteration nodes (iterations 1 and 2) under the Inner node
        var afterSuspension = StatementAt(app, "Calls.cs", "total += i;");
        var loopBody = roundHits.Where(hit => hit.Hit.BuildId == app.BuildId && hit.Hit.StatementId == afterSuspension).ToList();
        Assert.Equal([1L, 2L], loopBody.Select(hit => (long)byId[hit.Hit.ExecutionNodeId].Iteration).Distinct().Order());
        Assert.All(loopBody, hit => Assert.Equal("Inner", MethodOfNode(byId[byId[hit.Hit.ExecutionNodeId].ParentNodeId])));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);

        ExecutionNodeEntry MethodNodeOf(long nodeId)
        {
            var node = byId[nodeId];
            return node.Iteration > 0 ? MethodNodeOf(node.ParentNodeId) : node;
        }

        List<ExecutionNodeEntry> MethodChain(long nodeId)
        {
            var chain = new List<ExecutionNodeEntry>();
            for (var id = nodeId; id != 0 && byId.TryGetValue(id, out var node); id = node.ParentNodeId)
            {
                if (node.Iteration == 0)
                {
                    chain.Insert(0, node);
                }
            }

            return chain;
        }

        string MethodOfNode(ExecutionNodeEntry node) => MethodOf(projects.Single(project => project.BuildId == node.BuildId), node.EntryStatementId);
    }

    /// <summary>
    /// A call that has been waiting since before the Tracepoints were placed becomes a node from the first resume after that, and a method called from there becomes its child (the same as state machine async).
    /// </summary>
    [Fact]
    public async Task CallWaitingBeforeTracepoints_ShouldBecomeANodeFromTheNextResume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync(TestConstants.RuntimeAsyncAppProjectPath);
        var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(Fixture.Client, handle.ProcessId);
        var app = await DebuggerAssertions.AssertProjectWithInstrumentationMapReceivedAsync(observedProcess, TestConstants.RuntimeAsyncAppProjectName, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Waiting);
        await handle.WaitForOutputContainsAsync(TestConstants.DebugeeOutput.WaitingStarted, ct);
        var revision = await DebuggeeScenario.EnableAllTracepointsAsync(Fixture.Client, app, ct);
        var (afterResume, childBody) = (StatementAt(app, "Waiting.cs", "step++;"), StatementAt(app, "Waiting.cs", "var doubled = step * 2;"));

        // Wait by the Applied Report until it takes effect, then send tick 3 times (1 tick resumes the waiting call for only 1 iteration)
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        for (var i = 0; i < 3; i++)
        {
            await handle.SendLineAsync(TestConstants.DebugeeCommands.Tick);
        }

        var executionNodes = Fixture.Client.GetProcesses().Single(process => process.RunId == observedProcess.RunId).ExecutionNodes;
        IReadOnlyList<TraceHitEntry> hits = [];
        Dictionary<long, ExecutionNodeEntry> byId = [];
        await TestWait.UntilAsync(
            () =>
            {
                hits = [.. (Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, app.BuildId, 1, ulong.MaxValue)?.Records ?? []).SelectMany(record => record.Hits()).OrderBy(hit => hit.Seq)];
                byId = executionNodes.CollectWithAncestors(hits.Select(hit => hit.ExecutionNodeId)).ToDictionary(node => node.NodeId);
                return hits.Count(hit => hit.StatementId == afterResume) >= 3 && hits.Any(hit => hit.StatementId == childBody);
            },
            "hits after three resumes of the waiting call",
            ct);

        // The statement after the resume points at the node of the waiting call (RunAsync), and it stays the same node at every resume.
        // All 3 resumes are after the Applied Report, so all 3 have a node
        var resumed = hits.Where(hit => hit.StatementId == afterResume).ToList();
        Assert.Equal(3, resumed.Count);
        Assert.All(resumed, hit => Assert.NotEqual(0, hit.ExecutionNodeId));
        var waitingNode = MethodNodeOf(resumed[0].ExecutionNodeId);
        Assert.Equal("RunAsync", MethodOf(app, waitingNode.EntryStatementId));
        Assert.All(resumed, hit => Assert.Equal(waitingNode.NodeId, MethodNodeOf(hit.ExecutionNodeId).NodeId));

        // The Child called after the resume is a child of that node (an iteration node may be in between)
        var children = hits.Where(hit => hit.StatementId == childBody && hit.Seq > resumed[0].Seq).ToList();
        Assert.NotEmpty(children);
        Assert.All(children, hit =>
        {
            var childNode = byId[hit.ExecutionNodeId];
            Assert.Equal("Child", MethodOf(app, childNode.EntryStatementId));
            Assert.Equal(waitingNode.NodeId, MethodNodeOf(childNode.ParentNodeId).NodeId);
        });

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);

        ExecutionNodeEntry MethodNodeOf(long nodeId)
        {
            var node = byId[nodeId];
            return node.Iteration > 0 ? MethodNodeOf(node.ParentNodeId) : node;
        }
    }

    /// <summary>
    /// Waits by the Applied Report until the placed revision (<paramref name="revision"/>) has taken effect, then sends trace only once, and waits for a round that has a node at its entry and in which every call reached its last statement.
    /// </summary>
    /// <remarks>The debuggee finishes awaiting the round (RoundAsync) before reading the next input, so the one round sent starts after the application, and everything up to the continuations of the calls in it is observed.</remarks>
    /// <param name="roundStart">A statement before the first suspension of RoundAsync. If the hit here has a node, the node was made at the entry (a node made at a resume is attached only to statements after the suspension).</param>
    private async Task<(IReadOnlyList<TaggedHit> Hits, IReadOnlyList<ExecutionNodeEntry> Nodes, int Round)> CollectAWholeRoundAsync(
        DebuggeeProcessHandle handle,
        ObservedProcess observedProcess,
        long revision,
        IReadOnlyList<ObservedProject> projects,
        Guid appBuildId,
        int roundStart,
        IReadOnlyList<(int StatementId, char Kind)> lastStatements,
        CancellationToken ct)
    {
        await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(Fixture.Client, observedProcess, revision, ct);
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
        IReadOnlyList<TaggedHit> hits = [];
        IReadOnlyList<ExecutionNodeEntry> nodes = [];
        var round = 0;
        await TestWait.UntilAsync(
            () =>
            {
                hits = [.. projects.SelectMany(project =>
                    (Fixture.Client.CaptureTraceTickHistory(observedProcess.RunId, project.BuildId, 1, ulong.MaxValue)?.Records ?? [])
                        .SelectMany(record => record.Hits())
                        .Select(hit => new TaggedHit(hit, MethodOf(project, hit.StatementId), ValueOf(hit, "tag"), int.TryParse(ValueOf(hit, "round"), out var number) ? number : 0)))];
                nodes = observedProcess.ExecutionNodes.CollectWithAncestors(hits.Select(hit => hit.Hit.ExecutionNodeId));
                var roundsWithNode = hits.Where(hit => hit.Hit.BuildId == appBuildId && hit.Hit.StatementId == roundStart && hit.Round > 0 && hit.Hit.ExecutionNodeId != 0).Select(hit => hit.Round);
                round = roundsWithNode.Where(candidate => lastStatements.All(last => hits.Any(hit =>
                        hit.Hit.BuildId == appBuildId && hit.Hit.StatementId == last.StatementId
                        && hit.Tag == last.Kind + candidate.ToString(System.Globalization.CultureInfo.InvariantCulture))))
                    .DefaultIfEmpty(0).Min();
                return round > 0;
            },
            "a whole round of calls traced from its start",
            ct);

        return (hits, nodes, round);
    }

    /// <summary>Only the name of the method, from the method name in the Map (`Namespace.Type.Method(int, string)`).</summary>
    private static string MethodOf(ObservedProject project, int statementId)
    {
        var map = project.InstrumentationMap!;
        var statement = map.StatementMappings[statementId];
        var methods = map.FileMappings[statement.FileId].MethodMappings;
        if (statement.MethodId < 0 || statement.MethodId >= methods.Count)
        {
            return $"<method {statement.MethodId}>";
        }

        var name =map.FileMappings[statement.FileId].MethodMappings[statement.MethodId].MethodName;
        var head = name.Split('(')[0];
        return head[(head.LastIndexOf('.') + 1)..];
    }

    /// <summary>Looks up the statement that starts on a line from the file and the text of the line (statement ids are not hard-coded).</summary>
    private static int StatementAt(ObservedProject project, string fileName, string text)
    {
        var map = project.InstrumentationMap!;
        var file = Enumerable.Range(0, map.FileMappings.Count).Single(id => map.FileMappings[id].FileRelativePath.EndsWith(fileName, StringComparison.Ordinal));
        var lines = File.ReadAllLines(Path.Combine(project.ProjectRootPath, map.FileMappings[file].FileRelativePath));
        return Enumerable.Range(0, map.StatementMappings.Count)
            .Single(id => map.StatementMappings[id].FileId == file && lines[map.StatementMappings[id].Span.StartLine - 1].Contains(text, StringComparison.Ordinal));
    }

    private static string? ValueOf(TraceHitEntry hit, string name) => hit.Locals.FirstOrDefault(variable => variable.Name == name)?.Summary;

    private sealed record TaggedHit(TraceHitEntry Hit, string Method, string? Tag, int Round);
}
