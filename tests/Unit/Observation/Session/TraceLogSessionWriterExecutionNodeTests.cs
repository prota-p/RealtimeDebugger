using RealtimeDebugger.Tests.Unit.Observation.Support;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using static RealtimeDebugger.Tests.Unit.Observation.Support.TraceLogSessionWriterInputs;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>
/// TraceLogSessionWriter writes Execution Nodes to the node chunks directly under the run (`execution-nodes/`):
/// when writing a hit, it traces the parents in the table of the run and writes the nodes not yet written in that chunk, parents first. Even many nodes do not push out hit lines, and discarded nodes remain in the node chunks.
/// </summary>
public sealed class TraceLogSessionWriterExecutionNodeTests
{
    private const string NodeDirectory = "execution-nodes";

    private static ExecutionNodeEntry Node(long nodeId, long parentNodeId, int entryStatementId, int threadId = 1)
        => new(BuildId, nodeId, parentNodeId, entryStatementId, threadId);

    private static string? TypeOf(JsonElement line) => line.TryGetProperty("type", out var value) ? value.GetString() : null;

    private static bool IsHit(JsonElement line) => !line.TryGetProperty("type", out _);

    private static List<JsonElement> NodeFileLines(RecordingSessionFileWriter fileWriter)
        => JsonLines.Parse(string.Concat(fileWriter.Appends.Where(append => append.FilePath.Contains(NodeDirectory, StringComparison.Ordinal)).Select(append => append.Content)));

    private static List<JsonElement> ProjectFileLines(RecordingSessionFileWriter fileWriter)
        => JsonLines.Parse(string.Concat(fileWriter.Appends.Where(append => !append.FilePath.Contains(NodeDirectory, StringComparison.Ordinal)).Select(append => append.Content)));

    private static long[] NodeIds(IEnumerable<JsonElement> lines)
        => [.. lines.Where(line => TypeOf(line) == "node").Select(line => line.GetProperty("node").GetInt64())];

    [Fact]
    public async Task NodesOfAHit_ShouldBeWrittenToTheRunFile_WithTheirAncestors_AndWithoutTick()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        // The table has 3 nodes. The hits point only to 8, so only 8 and its parent 7 are written (9, which no hit points to, is not written)
        DeliverTick(
            writer,
            CreateProject(BuildMap()),
            tickSeq: 5,
            BaseTime,
            events: [Hit(1, 1, ("a", "1")) with { ExecutionNodeId = 8 }, Hit(2, 1, ("a", "2"))],
            executionNodes: [Node(7, 0, entryStatementId: 0), Node(8, 7, entryStatementId: 2), Node(9, 7, entryStatementId: 0)]);
        await writer.DisposeAsync();

        // The node chunks are directly under the run (outside the project folders), and their names and splits are the same as the trace-log
        var nodeFile = Assert.Single(fileWriter.Appends.Select(append => append.FilePath).Where(path => path.Contains(NodeDirectory, StringComparison.Ordinal)).Distinct());
        Assert.EndsWith(Path.Combine(NodeDirectory, "ticks-000000-000599.jsonl"), nodeFile);
        Assert.True(SessionFileLayout.IsRunDirectoryName(Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(nodeFile)))));

        var lines = NodeFileLines(fileWriter);
        Assert.Equal(["meta", "node", "node"], lines.Select(TypeOf));
        Assert.Equal((RunId, 0ul, 599ul), (lines[0].GetProperty("runId").GetGuid(), lines[0].GetProperty("tickRange")[0].GetUInt64(), lines[0].GetProperty("tickRange")[1].GetUInt64()));

        // Parents first. A node without a parent does not write parent. The position (file / line / method) is that of the entry statement, and every line has project and build. There is no tick
        var (root, child) = (lines[1], lines[2]);
        Assert.Equal((7L, 0, 10, "Order.Place"), (root.GetProperty("node").GetInt64(), root.GetProperty("stmtId").GetInt32(), root.GetProperty("line").GetInt32(), root.GetProperty("method").GetString()));
        Assert.False(root.TryGetProperty("parent", out _));
        Assert.False(root.TryGetProperty("tick", out _));
        Assert.Equal((8L, 7L, "App/Order.cs", "Order.Cancel", 1), (child.GetProperty("node").GetInt64(), child.GetProperty("parent").GetInt64(), child.GetProperty("file").GetString(), child.GetProperty("method").GetString(), child.GetProperty("thread").GetInt32()));
        Assert.All([root, child], line => Assert.Equal((ProjectStableKey, BuildId), (line.GetProperty("project").GetString(), line.GetProperty("buildId").GetGuid())));

        // The trace-log of the project has no node lines. A hit inside a node has node, and a hit outside any node does not have the field
        var projectLines = ProjectFileLines(fileWriter);
        Assert.Equal(["meta", null, null], projectLines.Select(TypeOf));
        Assert.Equal(8L, projectLines[1].GetProperty("node").GetInt64());
        Assert.False(projectLines[2].TryGetProperty("node", out _));
    }

    /// <summary>The wait lines (start, end) and the held list also point to nodes, and those nodes are written to the node chunks with their ancestors even at a tick without hits. A wait without a node does not have the field.</summary>
    [Fact]
    public async Task NodesOfWaitEventsAndHeld_ShouldBeWrittenWithTheirAncestors_EvenWithoutHits()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());
        ExecutionNodeEntry[] nodes = [Node(7, 0, 0), Node(8, 7, 2), Node(9, 7, 0), Node(10, 0, 0), Node(11, 0, 1)];

        DeliverTick(
            writer, project, tickSeq: 5, BaseTime, events:
            [
                new WaitStartEntry(BuildId, 2, 1, BaseTime, LimitMs: null, ExecutionNodeId: 8, Seq: 1),
                new WaitEndEntry(BuildId, 1, 2, HitBaseTime, WaitEndReason.Elapsed, WaitedMs: 30, LimitMs: 30, ExecutionNodeId: 9, Seq: 2),
                new WaitStartEntry(BuildId, 1, 3, BaseTime, LimitMs: null, Seq: 3),
            ],
            executionNodes: nodes,
            held: HeldLists.Of(HeldLists.Thread(statementId: 1, threadId: 4, BaseTime, nodeId: 11)));
        DeliverTick(
            writer, project, tickSeq: 6, BaseTime, executionNodes: nodes,
            events: [new WaitEndEntry(BuildId, 2, 1, BaseTime, WaitEndReason.Resume, WaitedMs: 5, LimitMs: null, ExecutionNodeId: 8, Seq: 4)]);
        await writer.DisposeAsync();

        // 10, which no trace event points to, is not written. The node of the end line is not added because it is already written
        Assert.Equal([7L, 8L, 9L, 11L], NodeIds(NodeFileLines(fileWriter)));
        var waits = ProjectFileLines(fileWriter).Where(line => TypeOf(line) is "waitStart" or "waitEnd").ToList();
        Assert.Equal(
            [("waitStart", 8L), ("waitEnd", 9L), ("waitStart", 0L), ("waitEnd", 8L)],
            waits.Select(line => (TypeOf(line)!, line.TryGetProperty("node", out var node) ? node.GetInt64() : 0L)));
    }

    /// <summary>The `node` of a wait line can be read back. A line without the field has no node (0).</summary>
    [Fact]
    public void WaitLines_ShouldRoundTripTheNode()
    {
        var map = BuildMap();
        long RoundTrip(TraceEventEntry wait)
            => Assert.IsAssignableFrom<TraceLogJsonlFormatter.TraceLogEventLine>(TraceLogJsonlFormatter.TryParseLine(TraceLogJsonlFormatter.FormatEvent(map, 5, wait)))
                .ToEntry(BuildId).ExecutionNodeId;

        Assert.Equal(8, RoundTrip(new WaitStartEntry(BuildId, 2, 1, BaseTime, LimitMs: null, ExecutionNodeId: 8, Seq: 1)));
        Assert.Equal(9, RoundTrip(new WaitEndEntry(BuildId, 1, 2, HitBaseTime, WaitEndReason.Elapsed, WaitedMs: 30, LimitMs: 30, ExecutionNodeId: 9, Seq: 2)));
        Assert.Equal(0, RoundTrip(new WaitStartEntry(BuildId, 2, 1, BaseTime, LimitMs: 100, Seq: 3)));
    }

    [Fact]
    public async Task NodeOfAnotherProject_ShouldBeWrittenWithItsOwnProject()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var libraryBuildId = Guid.Parse("2c2c2c2c-0000-4000-8000-000000000004");
        var library = CreateProject(new ProjectInstrumentationMapBuilder()
            .WithBuildId(libraryBuildId)
            .WithProjectStableKey("tests/debuggees/Library")
            .AddFile("Lib\\Util.cs", ("Util.Run", 0))
            .AddStatement(fileId: 0, methodId: 0, startLine: 3)
            .Build());

        // The parent (7) is a method call of another project (Library). The hit points to node 8 of TestProject
        ExecutionNodeEntry[] nodes = [new(libraryBuildId, 7, 0, 0, 1), Node(8, 7, entryStatementId: 2)];
        DeliverTick(writer, library, tickSeq: 4, BaseTime, events: [], executionNodes: nodes);
        DeliverTick(writer, CreateProject(BuildMap()), tickSeq: 5, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }], executionNodes: nodes);
        await writer.DisposeAsync();

        var lines = NodeFileLines(fileWriter);
        Assert.Equal([7L, 8L], NodeIds(lines));
        Assert.Equal(
            ("tests/debuggees/Library", libraryBuildId, "Lib/Util.cs", "Util.Run"),
            (lines[1].GetProperty("project").GetString(), lines[1].GetProperty("buildId").GetGuid(), lines[1].GetProperty("file").GetString(), lines[1].GetProperty("method").GetString()));
        Assert.Equal(ProjectStableKey, lines[2].GetProperty("project").GetString());
    }

    [Fact]
    public async Task Node_ShouldBeWrittenOncePerChunk_AndAgainWithAncestorsInTheNextChunk()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());
        ExecutionNodeEntry[] nodes = [Node(7, 0, 0), Node(8, 7, 2), Node(9, 8, 2)];

        // Ticks 5 and 6 are in the same chunk. The second hit adds only the child (9) of the already written 8. Tick 12 is in the next chunk, so it is written again with its ancestors
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }], executionNodes: nodes);
        DeliverTick(writer, project, tickSeq: 6, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }, Hit(1, 1) with { ExecutionNodeId = 9 }], executionNodes: nodes);
        DeliverTick(writer, project, tickSeq: 12, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 9 }], executionNodes: nodes);
        await writer.DisposeAsync();

        List<JsonElement> ChunkLines(string fileName)
            => JsonLines.Parse(string.Concat(fileWriter.Appends
                .Where(append => append.FilePath.EndsWith(Path.Combine(NodeDirectory, fileName), StringComparison.Ordinal))
                .Select(append => append.Content)));
        Assert.Equal([7L, 8L, 9L], NodeIds(ChunkLines("ticks-000000-000009.jsonl")));
        Assert.Equal([7L, 8L, 9L], NodeIds(ChunkLines("ticks-000010-000019.jsonl")));
    }

    [Fact]
    public void NodeFileLines_ShouldRoundTrip_AndBrokenNodeLinesShouldBeRejected()
    {
        var map = BuildMap();

        var node = Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileNodeLine>(ExecutionNodeJsonlFormatter.ParseLine(ExecutionNodeJsonlFormatter.FormatNode(map, Node(8, 7, 2, threadId: 3))));
        Assert.Equal(Node(8, 7, 2, threadId: 3), node.Node);

        // A node whose Map is unknown (the project could not be frozen) has an empty position, but its number, parent and build are restored
        var root = Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileNodeLine>(ExecutionNodeJsonlFormatter.ParseLine(ExecutionNodeJsonlFormatter.FormatNode(map: null, Node(7, 0, 0))));
        Assert.Equal(Node(7, 0, 0), root.Node);

        var meta = Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileMetaLine>(ExecutionNodeJsonlFormatter.ParseLine(ExecutionNodeJsonlFormatter.FormatMeta(RunId, 100, 0, 599, startedAt: null)));
        Assert.Equal(RunId, meta.RunId);

        // The hit line keeps the node number
        var hit = Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(TraceLogJsonlFormatter.FormatHit(map, 5, Hit(1, 1) with { ExecutionNodeId = 8 })));
        Assert.Equal(8, hit.ExecutionNodeId);
        Assert.Equal(0, Assert.IsType<TraceLogJsonlFormatter.TraceLogHitLine>(TraceLogJsonlFormatter.TryParseLine(TraceLogJsonlFormatter.FormatHit(map, 5, Hit(1, 1)))).ExecutionNodeId);

        // A node line whose number is 0 or less, or that lacks a required field (number, build), is a broken line. A node line in the trace-log of a project is a broken line too
        Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileBrokenLine>(ExecutionNodeJsonlFormatter.ParseLine($$"""{"type":"node","node":0,"buildId":"{{BuildId}}","stmtId":0,"thread":1}"""));
        Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileBrokenLine>(ExecutionNodeJsonlFormatter.ParseLine("""{"type":"node","node":3,"stmtId":0,"thread":1}"""));
        Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileBrokenLine>(ExecutionNodeJsonlFormatter.ParseLine("not json"));
        Assert.IsType<TraceLogJsonlFormatter.TraceLogBrokenLine>(TraceLogJsonlFormatter.TryParseLine("""{"type":"node","tick":5,"node":3,"stmtId":0,"thread":1}"""));
    }

    /// <summary>The line of an iteration node has `iteration` (from 1), and its position is the head statement of the loop. The line of a method node does not have the field. A line that writes 0 or less is a broken line.</summary>
    [Fact]
    public void IterationNodeLine_ShouldCarryIteration_AndMethodNodeLineShouldOmitIt()
    {
        var map = BuildMap();
        var iterationNode = Node(8, 7, 2) with { Iteration = 4_294_967_299 };

        var written = ExecutionNodeJsonlFormatter.FormatNode(map, iterationNode);

        Assert.Equal(4_294_967_299, JsonLines.Parse(written).Single().GetProperty("iteration").GetInt64());
        Assert.Equal(iterationNode, Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileNodeLine>(ExecutionNodeJsonlFormatter.ParseLine(written)).Node);
        Assert.False(JsonLines.Parse(ExecutionNodeJsonlFormatter.FormatNode(map, Node(7, 0, 0))).Single().TryGetProperty("iteration", out _));
        Assert.IsType<ExecutionNodeJsonlFormatter.NodeFileBrokenLine>(ExecutionNodeJsonlFormatter.ParseLine(
            $$"""{"type":"node","node":3,"buildId":"{{BuildId}}","stmtId":0,"thread":1,"iteration":0}"""));
    }

    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public async Task NodesThatCouldNotBeAppended_ShouldBeCountedAsLostInTheNodeFile_WithItsMeta()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());
        ExecutionNodeEntry[] nodes = [Node(7, 0, 0), Node(8, 7, 2)];

        // Only the first append to the node chunk (meta and 2 nodes) fails. The hit line is written to the trace-log of the project
        fileWriter.FailNextAppendTo(NodeDirectory);
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }], executionNodes: nodes);
        await writer.DisposeAsync();

        Assert.Single(ProjectFileLines(fileWriter), IsHit);
        var nodeLines = NodeFileLines(fileWriter);
        Assert.Equal(["meta", "lost"], nodeLines.Select(TypeOf));
        Assert.Equal(
            ("writer", "appendFailed", "executionNode", 2L, 5ul, 5ul),
            (nodeLines[1].GetProperty("origin").GetString(), nodeLines[1].GetProperty("reason").GetString(), nodeLines[1].GetProperty("kind").GetString(),
                nodeLines[1].GetProperty("count").GetInt64(), nodeLines[1].GetProperty("fromTick").GetUInt64(), nodeLines[1].GetProperty("toTick").GetUInt64()));
    }

    [Fact]
    public async Task HitWhoseNodeIsNotInTheTable_ShouldStillBeWritten_WithoutNodeLines()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        // A hit that points to a node discarded from the table (limit). The hit is written keeping the node number, and nothing is written to the node file
        DeliverTick(writer, CreateProject(BuildMap()), tickSeq: 5, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }], executionNodes: []);
        await writer.DisposeAsync();

        Assert.Equal(8L, Assert.Single(ProjectFileLines(fileWriter), IsHit).GetProperty("node").GetInt64());
        Assert.Empty(NodeIds(NodeFileLines(fileWriter)));
    }
}
