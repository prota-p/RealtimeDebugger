using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Support.TraceLogSessionWriterInputs;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>
/// TraceLogSessionWriter also cuts chunks by size: when the size cap is exceeded, it writes to a new chunk from the next tick, and discards no lines.
/// The number of retained chunks is the same, so with a large volume the older ones are deleted sooner (the same behavior as the records in memory). IO is a fake.
/// </summary>
public sealed class TraceLogSessionWriterSizeSplitTests
{
    private const string NodeDirectory = "execution-nodes";

    /// <summary>The number of characters of one hit line (with this as the size cap, 2 hits exceed it).</summary>
    private static int HitChars => TraceLogJsonlFormatter.FormatHit(BuildMap(), 5, Hit(0, 1, ("a", "1"))).Length;

    private static string? TypeOf(JsonElement line) => line.TryGetProperty("type", out var value) ? value.GetString() : null;

    /// <summary>The files in the order they were written, and the lines in them.</summary>
    private static List<(string Name, List<JsonElement> Lines)> Files(RecordingSessionFileWriter fileWriter, bool nodeFiles = false)
        => [.. fileWriter.Appends
            .Where(append => append.FilePath.Contains(NodeDirectory, StringComparison.Ordinal) == nodeFiles)
            .GroupBy(append => append.FilePath)
            .Select(file => (Path.GetFileName(file.Key), JsonLines.Parse(string.Concat(file.Select(append => append.Content)))))];

    private static ulong[] HitTicks(IEnumerable<JsonElement> lines)
        => [.. lines.Where(line => TypeOf(line) == null).Select(line => line.GetProperty("tick").GetUInt64())];

    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public async Task EventsBeyondTheSizeCap_ShouldContinueInANewChunkFromTheNextTick_WithoutLosingLines()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        writer.ChunkSizeCapChars = HitChars;
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());

        // Tick 2 is 3 times the size cap in one tick. Ticks 3 and 4 exceed the size cap again. Tick 12 is in the next grid cell
        DeliverTick(writer, project, tickSeq: 2, BaseTime, events: [Hit(0, 1, ("a", "1")), Hit(0, 1, ("a", "2")), Hit(0, 1, ("a", "3"))]);
        DeliverTick(writer, project, tickSeq: 3, BaseTime, events: [Hit(0, 1, ("a", "4"))]);
        DeliverTick(writer, project, tickSeq: 4, BaseTime, events: [Hit(0, 1, ("a", "5"))]);
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "6"))]);
        DeliverTick(writer, project, tickSeq: 12, BaseTime, events: [Hit(0, 1, ("a", "7"))]);
        await writer.DisposeAsync();

        var files = Files(fileWriter);

        // The lines of one tick are not split (that tick is written completely even past the size cap). The name of a cut chunk starts at the tick of the cut and ends at the end of the grid cell
        Assert.Equal(
            ["ticks-000000-000009.jsonl", "ticks-000003-000009.jsonl", "ticks-000005-000009.jsonl", "ticks-000010-000019.jsonl"],
            files.Select(file => file.Name));
        Assert.Equal([[2ul, 2ul, 2ul], [3ul, 4ul], [5ul], [12ul]], files.Select(file => HitTicks(file.Lines)));

        // Name order is tick order (the reader looks up the chunk whose name has the largest start not exceeding the tick)
        Assert.Equal(files.Select(file => file.Name), files.Select(file => file.Name).Order(StringComparer.Ordinal));

        // Every chunk starts with meta, and the meta says its own start tick. Not a single line is lost
        Assert.All(files, file => Assert.Equal("meta", TypeOf(file.Lines[0])));
        Assert.Equal([0ul, 3ul, 5ul, 10ul], files.Select(file => file.Lines[0].GetProperty("tickRange")[0].GetUInt64()));
        Assert.Equal([9ul, 9ul, 9ul, 19ul], files.Select(file => file.Lines[0].GetProperty("tickRange")[1].GetUInt64()));
        Assert.DoesNotContain(files.SelectMany(file => file.Lines), line => TypeOf(line) == "lost");
    }

    [Fact]
    public async Task ChunksCutBySize_ShouldCountTowardTheRetainedChunks_AndRotatedShouldSayTheLastTickActuallyDeleted()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        options.SessionTraceLogRetainedChunks = 2;
        writer.ChunkSizeCapChars = HitChars;
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());

        // Cuts twice in the same grid cell (ticks 3 and 5). When the third is opened, the oldest chunk is deleted
        DeliverTick(writer, project, tickSeq: 2, BaseTime, events: [Hit(0, 1, ("a", "1")), Hit(0, 1, ("a", "2"))]);
        DeliverTick(writer, project, tickSeq: 3, BaseTime, events: [Hit(0, 1, ("a", "3")), Hit(0, 1, ("a", "4"))]);
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "5"))]);
        await writer.DisposeAsync();

        Assert.EndsWith("ticks-000000-000009.jsonl", Assert.Single(fileWriter.Deletes));

        // The name of the deleted chunk goes through tick 9, but it was written only through tick 2. The remaining lines from tick 3 are not said to be "deleted"
        var oldestRemaining = Files(fileWriter).Single(file => file.Name == "ticks-000003-000009.jsonl");
        Assert.Equal(2ul, Assert.Single(oldestRemaining.Lines, line => TypeOf(line) == "rotated").GetProperty("throughTick").GetUInt64());
    }

    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public async Task NodesBeyondTheSizeCap_ShouldContinueInANewNodeChunk_WithTheirAncestorsWrittenAgain()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        var map = BuildMap();
        ExecutionNodeEntry[] chain = [.. Enumerable.Range(1, 8).Select(id => new ExecutionNodeEntry(BuildId, id, id - 1, 0, 1))];

        // A size cap of one node line. 8 nodes exceed it (the trace event chunk does not exceed it yet with 1 hit)
        writer.ChunkSizeCapChars = Math.Max(ExecutionNodeJsonlFormatter.FormatNode(map, chain[^1]).Length, HitChars + 10);
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(map);

        DeliverTick(writer, project, tickSeq: 2, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }], executionNodes: chain);
        DeliverTick(writer, project, tickSeq: 3, BaseTime, events: [Hit(1, 1) with { ExecutionNodeId = 8 }], executionNodes: chain);
        await writer.DisposeAsync();

        // Node chunks are cut by their own size. The new chunk writes the node the hit points to again with its ancestors (all the parents can be traced within one chunk)
        var nodeFiles = Files(fileWriter, nodeFiles: true);
        Assert.Equal(["ticks-000000-000009.jsonl", "ticks-000003-000009.jsonl"], nodeFiles.Select(file => file.Name));
        Assert.All(nodeFiles, file => Assert.Equal(
            Enumerable.Range(1, 8).Select(id => (long)id),
            file.Lines.Where(line => TypeOf(line) == "node").Select(line => line.GetProperty("node").GetInt64())));
        Assert.DoesNotContain(nodeFiles.SelectMany(file => file.Lines), line => TypeOf(line) == "lost");
    }

    [Fact]
    public async Task WrittenRange_ShouldBeReportedToTheProject_AsNotYetFull_ThenFull_WhenChunksAreNotCutBySize()
    {
        var (writer, fileWriter, project) = await StartWriterWithRunAsync(sizeCapChars: 5_000_000);

        DeliverTick(writer, project, tickSeq: 2, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForAppendCountAsync(1);

        // 2 chunks × 10 ticks are retained. Nothing has been deleted yet, so it is shorter than the window because "it has not run that long yet"
        Assert.Equal(new SessionFileRange(BaseTime, 20, SeekBackShortenedBy.NotYetFull), project.SessionFiles);

        DeliverTick(writer, project, tickSeq: 12, BaseTime.AddSeconds(1), events: [Hit(0, 1, ("a", "2"))]);
        DeliverTick(writer, project, tickSeq: 22, BaseTime.AddSeconds(2), events: [Hit(0, 1, ("a", "3"))]);
        await writer.DisposeAsync();

        // The oldest chunk was deleted. What remains starts from the time tick 12 began to be written
        Assert.Equal(new SessionFileRange(BaseTime.AddSeconds(1), 20, ShortenedBy: null), project.SessionFiles);
    }

    [Fact]
    public async Task WrittenRange_ShouldSayFileSize_WhenChunksCutBySizePushedOutOlderChunks()
    {
        var (writer, _, project) = await StartWriterWithRunAsync(sizeCapChars: HitChars);

        DeliverTick(writer, project, tickSeq: 2, BaseTime, events: [Hit(0, 1, ("a", "1")), Hit(0, 1, ("a", "2"))]);
        DeliverTick(writer, project, tickSeq: 3, BaseTime.AddSeconds(1), events: [Hit(0, 1, ("a", "3")), Hit(0, 1, ("a", "4"))]);
        DeliverTick(writer, project, tickSeq: 5, BaseTime.AddSeconds(2), events: [Hit(0, 1, ("a", "5"))]);
        await writer.DisposeAsync();

        // 20 ticks should be retained, but because of the cuts by size, only those from tick 3 remain
        Assert.Equal(new SessionFileRange(BaseTime.AddSeconds(1), 20, SeekBackShortenedBy.FileSize), project.SessionFiles);
    }

    /// <summary>A writer with a repository where the run is registered (a grid of 10 ticks, 2 chunks retained), and the project of that run.</summary>
    private static async Task<(TraceLogSessionWriter Writer, RecordingSessionFileWriter FileWriter, ObservedProject Project)> StartWriterWithRunAsync(int sizeCapChars)
    {
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder().WithRunId(RunId).WithStartTime(RunStartedAt).WithProject(BuildMap()).RegisterTo(repository);
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root", SessionTraceLogChunkTicks = 10, SessionTraceLogRetainedChunks = 2 };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Append | SessionFileOperation.Delete);
        var writer = new TraceLogSessionWriter(NullLogger<TraceLogSessionWriter>.Instance, options, fileWriter, processRepository: repository)
        {
            ChunkSizeCapChars = sizeCapChars,
        };
        await writer.StartAsync(TestContext.Current.CancellationToken);
        return (writer, fileWriter, process.GetProject(BuildId)!);
    }
}
