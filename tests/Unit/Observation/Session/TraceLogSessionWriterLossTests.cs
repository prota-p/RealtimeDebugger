using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Support.TraceLogSessionWriterInputs;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>Verifies the loss records of TraceLogSessionWriter (queue overflow of the writer, losses on the debuggee side). Losses are kept in lost lines, separated by where they were discarded and by run. IO is replaced with a fake, and it is pinned without real-time sleep.</summary>
public sealed class TraceLogSessionWriterLossTests
{
    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public async Task QueueOverflow_ShouldBeRecordedAsLostRecord()
    {
        var (writer, fileWriter, _) = CreateWriter();
        writer.QueueCapacity = 1;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());

        // The consumer is blocked during an append, and the capacity is exceeded while the queue is not released (deterministic).
        fileWriter.BlockNext(SessionFileOperation.Append);
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForBlockedWriterAsync();

        DeliverTick(writer, project, tickSeq: 6, BaseTime.AddMilliseconds(100),
            events: [Hit(0, 1, ("a", "2")), Hit(0, 1, ("a", "3")), Hit(0, 1, ("a", "4"))]);

        fileWriter.ReleaseBlocked();
        await writer.DisposeAsync();

        var allContent = string.Concat(fileWriter.Appends.Select(append => append.Content));
        var lostLine = JsonLines.Parse(allContent).Single(line =>
            line.TryGetProperty("type", out var type) && type.GetString() == "lost");
        Assert.Equal("writer", lostLine.GetProperty("origin").GetString());
        Assert.Equal("queueOverflow", lostLine.GetProperty("reason").GetString());
        Assert.Equal(2, lostLine.GetProperty("count").GetInt64());
        Assert.Equal(6ul, lostLine.GetProperty("fromTick").GetUInt64());
        Assert.Equal(6ul, lostLine.GetProperty("toTick").GetUInt64());
    }

    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public async Task SourceLoss_ShouldBeWrittenAsLostRecord_WithSourceOrigin()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(
            writer,
            project,
            tickSeq: 7,
            BaseTime,
            events: [Hit(0, 1, ("a", "1"))],
            sourceLosses: [ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 5, toTickSeq: 7, count: 900, firstSeq: 41)]);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        var lostLine = lines.Single(line => line.TryGetProperty("type", out var type) && type.GetString() == "lost");

        // It remains as the fact that it was discarded on the debuggee side, in a form distinguishable from losses on the writer side.
        Assert.Equal("source", lostLine.GetProperty("origin").GetString());
        Assert.Equal("eventBuffer", lostLine.GetProperty("reason").GetString());
        Assert.Equal(900, lostLine.GetProperty("count").GetInt64());
        // The discarded trace events are at the end of the sequence, so everything from the first discarded number on is lost
        Assert.Equal(41ul, lostLine.GetProperty("firstSeq").GetUInt64());

        // The window closed by the debuggee is used as is (it is not counted again on the writer side).
        Assert.Equal(5ul, lostLine.GetProperty("fromTick").GetUInt64());
        Assert.Equal(7ul, lostLine.GetProperty("toTick").GetUInt64());
    }

    /// <summary>What was discarded because of an internal inconsistency of the debuggee has reason `internal`. Reading it back from a Recording restores the same kind.</summary>
    [Fact]
    public void InternalSourceLoss_ShouldRoundTripThroughTheLostReason()
    {
        var buildId = Guid.NewGuid();
        var line = TraceLogJsonlFormatter.FormatLoss(ObservationLossEntry.FromSource(buildId, ObservationLossKind.Internal, 5, 7, 2));

        Assert.Equal("internal", JsonDocument.Parse(line).RootElement.GetProperty("reason").GetString());
        var parsed = Assert.IsType<TraceLogJsonlFormatter.TraceLogLostLine>(TraceLogJsonlFormatter.TryParseLine(line.TrimEnd('\n')));
        Assert.Equal(ObservationLossKind.Internal, TraceLogJsonlFormatter.ToLossEntry(parsed, buildId)?.Kind);
    }

    [Fact]
    public async Task SourceLossAndWriterLoss_ShouldBeRecordedAsSeparateLostRecords()
    {
        var (writer, fileWriter, _) = CreateWriter();
        writer.QueueCapacity = 1;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());

        // The consumer is blocked during an append to create a loss on the writer side (the same deterministic steps as the QueueOverflow test).
        fileWriter.BlockNext(SessionFileOperation.Append);
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForBlockedWriterAsync();

        // In the same tick, a loss report from the debuggee side and hits that overflow on the writer side are sent together.
        DeliverTick(
            writer,
            project,
            tickSeq: 6,
            BaseTime.AddMilliseconds(100),
            events: [Hit(0, 1, ("a", "2")), Hit(0, 1, ("a", "3")), Hit(0, 1, ("a", "4"))],
            sourceLosses: [ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 6, toTickSeq: 6, count: 12)]);

        fileWriter.ReleaseBlocked();
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        var lostLines = lines.Where(line => line.TryGetProperty("type", out var type) && type.GetString() == "lost").ToList();

        // If losses discarded at different places were folded into one window, the reader could not choose what to do (narrow the observation / look at the writer settings).
        Assert.Equal(2, lostLines.Count);
        var source = Assert.Single(lostLines, line => line.GetProperty("origin").GetString() == "source");
        Assert.Equal(12, source.GetProperty("count").GetInt64());
        var writerLoss = Assert.Single(lostLines, line => line.GetProperty("origin").GetString() == "writer");
        Assert.Equal("queueOverflow", writerLoss.GetProperty("reason").GetString());
        Assert.Equal(2, writerLoss.GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task UnknownSourceLossKind_ShouldKeepCount_WithUnknownReason()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(
            writer,
            project,
            tickSeq: 7,
            BaseTime,
            events: [Hit(0, 1, ("a", "1"))],
            sourceLosses: [ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.Unspecified, fromTickSeq: 7, toTickSeq: 7, count: 3)]);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        var lostLine = lines.Single(line => line.TryGetProperty("type", out var type) && type.GetString() == "lost");

        // Even if the kind is unknown, "3 were discarded in this window" can be written as a fact. Only the label is dropped.
        Assert.Equal("source", lostLine.GetProperty("origin").GetString());
        Assert.Equal("unknown", lostLine.GetProperty("reason").GetString());
        Assert.Equal(3, lostLine.GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task QueueOverflow_ShouldNotDropHeld_ButCountTraceEventsAsLost()
    {
        var (writer, fileWriter, _) = CreateWriter();
        writer.QueueCapacity = 1;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());

        // The consumer is blocked during an append, and the capacity is exceeded while the queue is not released (the same deterministic steps as the QueueOverflow test).
        fileWriter.BlockNext(SessionFileOperation.Append);
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForBlockedWriterAsync();

        // Trace events and a change of the list are sent in the same tick. Trace events (including wait starts and ends) are counted as losses, and only held is never discarded
        // (the list is a state; if it were dropped, the reader would misjudge what is held, and it would not be corrected until the list changes next).
        var at = BaseTime.AddMilliseconds(100);
        DeliverTick(
            writer,
            project,
            tickSeq: 6,
            at,
            events:
            [
                Hit(0, 1, ("a", "2")),
                Hit(0, 1, ("a", "3")),
                new WaitStartEntry(project.BuildId, StatementId: 0, ThreadId: 7, at, LimitMs: null),
                new WaitEndEntry(project.BuildId, StatementId: 0, ThreadId: 7, at, WaitEndReason.Resume, WaitedMs: 0, LimitMs: null),
            ],
            held: HeldLists.Of(HeldLists.Thread(statementId: 0, threadId: 9, at)));

        fileWriter.ReleaseBlocked();
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        var types = lines.Select(line => line.TryGetProperty("type", out var type) ? type.GetString() : "hit").ToList();

        Assert.Equal(1, types.Count(type => type == "held"));
        var lostLine = lines.Single(line => line.TryGetProperty("type", out var type) && type.GetString() == "lost");
        Assert.Equal("queueOverflow", lostLine.GetProperty("reason").GetString());
        Assert.Equal(3, lostLine.GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task QueueOverflow_ShouldRecordLostPerRun_WhenRunsDiffer()
    {
        var (writer, fileWriter, _) = CreateWriter();
        writer.QueueCapacity = 1;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var firstProcess = CreateProject(BuildMap());

        // The consumer is blocked during an append, so that the queue is not released (the same deterministic steps as the QueueOverflow test).
        fileWriter.BlockNext(SessionFileOperation.Append);
        DeliverTick(writer, firstProcess, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForBlockedWriterAsync();

        // 2 losses in the old run (process 100). The first fills the queue, and the remaining 2 are dropped.
        DeliverTick(writer, firstProcess, tickSeq: 6, BaseTime.AddMilliseconds(100),
            events: [Hit(0, 1, ("a", "2")), Hit(0, 1, ("a", "3")), Hit(0, 1, ("a", "4"))]);

        // The debuggee restarts while the losses are not collected yet = another run (process 200). 3 more are dropped in the new run.
        var secondRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var secondRunStart = BaseTime.AddMilliseconds(150);
        var secondProcess = CreateProject(BuildMap());
        DeliverTick(writer, secondProcess, tickSeq: 7, BaseTime.AddMilliseconds(200),
            events: [Hit(0, 1, ("b", "1")), Hit(0, 1, ("b", "2")), Hit(0, 1, ("b", "3"))],
            runId: secondRunId, runStartedAt: secondRunStart, processId: 200);

        fileWriter.ReleaseBlocked();
        await writer.DisposeAsync();

        // Losses are not summed across runs, and each belongs to the chunk of its own run.
        var firstRunLost = Assert.Single(
            LostLinesUnder(fileWriter, SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId)));
        Assert.Equal(2, firstRunLost.GetProperty("count").GetInt64());
        Assert.Equal(6ul, firstRunLost.GetProperty("fromTick").GetUInt64());

        var secondRunLost = Assert.Single(
            LostLinesUnder(fileWriter, SessionFileLayout.BuildRunDirectoryName(secondRunStart, secondRunId)));
        Assert.Equal(3, secondRunLost.GetProperty("count").GetInt64());
        Assert.Equal(7ul, secondRunLost.GetProperty("fromTick").GetUInt64());
    }

    [Fact]
    public async Task LostWindowStartingInPreviousChunk_ShouldBeWrittenToCurrentChunk_WithoutReopeningOrRotatingRetainedChunks()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        options.SessionTraceLogRetainedChunks = 2;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());

        // Creates chunk 0 (ticks 0 to 9) and chunk 1 (ticks 10 to 19).
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForAppendCountAsync(1);
        DeliverTick(writer, project, tickSeq: 12, BaseTime.AddSeconds(1), events: [Hit(0, 1, ("a", "2"))]);
        await fileWriter.WaitForAppendCountAsync(2);

        // After entering chunk 1, a loss window starting in the range of chunk 0 arrives (overflows are gathered before being written, so the start of the window stays before the boundary).
        DeliverTick(
            writer,
            project,
            tickSeq: 13,
            BaseTime.AddSeconds(2),
            events: [Hit(0, 1, ("a", "3"))],
            sourceLosses: [ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 8, toTickSeq: 13, count: 4)]);
        await writer.DisposeAsync();

        // The retained count (2) is not exceeded, so no chunk is deleted.
        Assert.Empty(fileWriter.Deletes);

        var contentByChunk = fileWriter.Appends
            .GroupBy(append => Path.GetFileName(append.FilePath))
            .ToDictionary(group => group.Key, group => JsonLines.Parse(string.Concat(group.Select(append => append.Content))));
        Assert.Equal(2, contentByChunk.Count);

        // Chunks are not reopened, so there is only one meta line, at the head of each chunk.
        foreach (var lines in contentByChunk.Values)
        {
            Assert.Equal("meta", lines[0].GetProperty("type").GetString());
            Assert.Single(lines, line => IsType(line, "meta"));
        }

        // The loss is written to the current chunk (ticks 10 to 19), with its own range (8 to 13).
        var currentChunk = contentByChunk[SessionFileLayout.BuildTraceLogChunkFileName(10, 19)];
        var lostLine = Assert.Single(currentChunk, line => IsType(line, "lost"));
        Assert.Equal(8ul, lostLine.GetProperty("fromTick").GetUInt64());
        Assert.Equal(13ul, lostLine.GetProperty("toTick").GetUInt64());
        Assert.Equal(2, currentChunk.Count(line => line.TryGetProperty("stmtId", out _)));
    }

    [Fact]
    [Trait("Spec", "Spec.Recording.NoSilentLoss")]
    public async Task DebuggerLoss_ShouldBeWrittenAsLostRecord_WithDebuggerOriginAndKind()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(
            writer,
            project,
            tickSeq: 7,
            BaseTime,
            events: [Hit(0, 1, ("a", "1"))],
            sourceLosses: [ObservationLossEntry.FromDebugger(project.BuildId, ObservationLossKind.TraceEvent, ObservationLossReason.UnknownTraceEventKind, 7, count: 2)]);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        var lostLine = Assert.Single(lines, line => IsType(line, "lost"));

        // What the tick processing of the debugger discarded can be distinguished from both debuggee losses and write losses. kind says what was discarded.
        Assert.Equal("debugger", lostLine.GetProperty("origin").GetString());
        Assert.Equal("unknownTraceEventKind", lostLine.GetProperty("reason").GetString());
        Assert.Equal("traceEvent", lostLine.GetProperty("kind").GetString());
        Assert.Equal(2, lostLine.GetProperty("count").GetInt64());
    }

    [Fact]
    public async Task AppendFailure_ShouldBeWrittenAsLostInTheNextBatch_WithTheChunkMeta()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());

        // Makes the append of the first batch (meta, the lost line of the Source Loss, 2 hits) fail.
        fileWriter.BlockNext(SessionFileOperation.Append);
        fileWriter.FailNext(SessionFileOperation.Append);
        DeliverTick(
            writer,
            project,
            tickSeq: 5,
            BaseTime,
            events: [Hit(0, 1, ("a", "1")), Hit(0, 1, ("a", "2"))],
            sourceLosses: [ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 3, toTickSeq: 4, count: 9)]);
        await fileWriter.WaitForBlockedWriterAsync();

        // The failure is let through before the next tick is queued (the next tick becomes the next batch).
        fileWriter.ReleaseBlocked();
        DeliverTick(writer, project, tickSeq: 6, BaseTime.AddMilliseconds(100), events: [Hit(0, 1, ("a", "3"))]);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));

        // The meta of the batch that could not be written is written again, and the chunk starts with meta.
        Assert.True(IsType(lines[0], "meta"));
        Assert.Single(lines, line => IsType(line, "meta"));

        // The hits that could not be written remain as a count and range, and the Source Loss carried with them remains with its window; neither is silent.
        // Whether both of the 2 hits of tick 5 go into the first batch depends on when the consumer wakes up. Either way "written count + lost count = 2", and no hit disappears silently.
        var lostLines = lines.Where(line => IsType(line, "lost")).ToList();
        var appendFailed = Assert.Single(lostLines, line => line.GetProperty("reason").GetString() == "appendFailed");
        Assert.Equal("writer", appendFailed.GetProperty("origin").GetString());
        Assert.Equal(5ul, appendFailed.GetProperty("fromTick").GetUInt64());
        var writtenTick5Hits = lines.Count(line => line.TryGetProperty("stmtId", out _) && line.GetProperty("tick").GetUInt64() == 5);
        Assert.Equal(2, appendFailed.GetProperty("count").GetInt64() + writtenTick5Hits);
        var source = Assert.Single(lostLines, line => line.GetProperty("origin").GetString() == "source");
        Assert.Equal(9, source.GetProperty("count").GetInt64());
        Assert.Equal(3ul, source.GetProperty("fromTick").GetUInt64());

        Assert.Single(lines, line => line.TryGetProperty("stmtId", out _) && line.GetProperty("tick").GetUInt64() == 6);
    }

    private static bool IsType(JsonElement line, string type)
        => line.TryGetProperty("type", out var value) && value.GetString() == type;

    private static List<JsonElement> LostLinesUnder(RecordingSessionFileWriter fileWriter, string runDirectoryName)
        => [.. fileWriter.Appends
            .Where(append => append.FilePath.Contains(
                Path.Combine("runs", runDirectoryName) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(append => JsonLines.Parse(append.Content))
            .Where(line => line.TryGetProperty("type", out var type) && type.GetString() == "lost")];
}
