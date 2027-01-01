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

/// <summary>
/// Verifies chunk appends (the shape of the lines), retention, and per-run separation of the destination in TraceLogSessionWriter. IO is replaced with a fake, and it is pinned without real-time sleep.
/// For loss records, see <see cref="TraceLogSessionWriterLossTests"/>.
/// </summary>
public sealed class TraceLogSessionWriterTests
{
    [Fact]
    public async Task FirstHit_ShouldAppendChunk_WithMetaAndResolvedHitLine()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(statementId: 0, threadId: 7, ("a", "10"), ("b", "20"))]);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        var append = Assert.Single(fileWriter.Appends);
        Assert.Equal(ChunkPath(0, 599), append.FilePath);

        var lines = JsonLines.Parse(append.Content);
        Assert.Equal(2, lines.Count);
        Assert.Equal("meta", lines[0].GetProperty("type").GetString());
        Assert.Equal(ProjectStableKey, lines[0].GetProperty("project").GetString());
        Assert.Equal(RunId, lines[0].GetProperty("runId").GetGuid());
        Assert.Equal(100, lines[0].GetProperty("processId").GetInt32());
        Assert.Equal([0ul, 599ul], lines[0].GetProperty("tickRange").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());
        Assert.Equal(BaseTime, lines[0].GetProperty("startedAt").GetDateTimeOffset());

        // The meta has no interpolation anchor (tickMs). Each trace event line has its own wall-clock time.
        Assert.False(lines[0].TryGetProperty("tickMs", out _));

        Assert.Equal(5ul, lines[1].GetProperty("tick").GetUInt64());
        Assert.Equal(HitBaseTime, lines[1].GetProperty("at").GetDateTimeOffset());
        Assert.Equal(0, lines[1].GetProperty("stmtId").GetInt32());
        Assert.Equal("App/Order.cs", lines[1].GetProperty("file").GetString());
        Assert.Equal(10, lines[1].GetProperty("line").GetInt32());
        Assert.Equal("Order.Place", lines[1].GetProperty("method").GetString());
        Assert.Equal(7, lines[1].GetProperty("thread").GetInt32());
        // locals is an array of value trees (ordered; it has types and kinds, and children and the evaluation status are omitted when default).
        var values = lines[1].GetProperty("locals").EnumerateArray().ToList();
        Assert.Equal(["a", "b"], values.Select(value => value.GetProperty("name").GetString()));
        Assert.Equal(["10", "20"], values.Select(value => value.GetProperty("summary").GetString()));
        Assert.Equal("Int32", values[0].GetProperty("type").GetString());
        Assert.Equal("primitive", values[0].GetProperty("kind").GetString());
        Assert.False(values[0].TryGetProperty("children", out _));
        Assert.False(values[0].TryGetProperty("status", out _));
    }

    /// <summary>The start and end of a wait are lines that, like a hit, have a number, a position and their own wall-clock time. A finite limit, the reason for leaving, and the time waited are fields, and what is absent is not written.</summary>
    [Fact]
    public async Task WaitEvents_ShouldBeWrittenAsResolvedWaitStartAndEndRows()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        var startedAt = BaseTime.AddMilliseconds(-120);
        var endedAt = BaseTime.AddMilliseconds(37).AddTicks(5);
        DeliverTick(
            writer,
            project,
            tickSeq: 5,
            BaseTime,
            events:
            [
                new WaitStartEntry(project.BuildId, StatementId: 0, ThreadId: 7, startedAt, LimitMs: null, Seq: 11),
                new WaitEndEntry(project.BuildId, StatementId: 0, ThreadId: 7, endedAt, WaitEndReason.Resume, WaitedMs: 157, LimitMs: 3000, Seq: 12),
            ]);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        // The 2 records of one tick can be split into several appends depending on when the bounded queue is split into batches.
        // The number of appends is not part of the specification, so only that there is 1 chunk and the line contents after concatenation are verified (the same way as the QueueOverflow test).
        Assert.All(fileWriter.Appends, append => Assert.Equal(ChunkPath(0, 599), append.FilePath));
        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        Assert.Equal(3, lines.Count);
        Assert.Equal("meta", lines[0].GetProperty("type").GetString());

        Assert.Equal("waitStart", lines[1].GetProperty("type").GetString());
        Assert.Equal((5ul, 11ul), (lines[1].GetProperty("tick").GetUInt64(), lines[1].GetProperty("seq").GetUInt64()));
        Assert.Equal(startedAt, lines[1].GetProperty("at").GetDateTimeOffset());
        Assert.Equal(0, lines[1].GetProperty("stmtId").GetInt32());
        Assert.Equal("App/Order.cs", lines[1].GetProperty("file").GetString());
        Assert.Equal("Order.Place", lines[1].GetProperty("method").GetString());
        Assert.Equal(7, lines[1].GetProperty("thread").GetInt32());
        Assert.False(lines[1].TryGetProperty("limitMs", out _));

        Assert.Equal("waitEnd", lines[2].GetProperty("type").GetString());
        Assert.Equal(12ul, lines[2].GetProperty("seq").GetUInt64());
        Assert.Equal(endedAt, lines[2].GetProperty("at").GetDateTimeOffset());
        Assert.Equal("resume", lines[2].GetProperty("reason").GetString());
        Assert.Equal((157, 3000), (lines[2].GetProperty("waitedMs").GetInt32(), lines[2].GetProperty("limitMs").GetInt32()));
        Assert.Equal(7, lines[2].GetProperty("thread").GetInt32());
    }

    /// <summary>The held list is one whole line (held) only at the ticks where it changed. A tick with the same list is not written, and the tick where it becomes empty writes an empty list.</summary>
    [Fact]
    public async Task Held_ShouldBeWrittenOnlyWhenTheListChanges_IncludingWhenItBecomesEmpty()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        var held = HeldLists.Of(HeldLists.Thread(statementId: 0, threadId: 7, BaseTime, startSeq: 11, limitMs: 500));
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [], held: held);
        DeliverTick(writer, project, tickSeq: 6, BaseTime.AddMilliseconds(100), events: [], held: held);
        DeliverTick(writer, project, tickSeq: 7, BaseTime.AddMilliseconds(200), events: [], held: HeldLists.Empty);
        await fileWriter.WaitForAppendCountAsync(1);
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)))
            .Where(line => line.GetProperty("type").GetString() == "held")
            .ToList();
        Assert.Equal([5ul, 7ul], lines.Select(line => line.GetProperty("tick").GetUInt64()));
        var thread = Assert.Single(lines[0].GetProperty("threads").EnumerateArray());
        Assert.Equal((0, 7, 500, 11ul), (thread.GetProperty("stmtId").GetInt32(), thread.GetProperty("thread").GetInt32(), thread.GetProperty("limitMs").GetInt32(), thread.GetProperty("startSeq").GetUInt64()));
        Assert.Equal(BaseTime, thread.GetProperty("since").GetDateTimeOffset());
        Assert.Empty(lines[1].GetProperty("threads").EnumerateArray());
    }

    /// <summary>The current set is one line only at the ticks where it switched (currentSet; before the trace events of that tick). The first known set does not become a line; the first line of the chunk (meta) says it. A change of only the name is not written.</summary>
    [Fact]
    public async Task CurrentSet_ShouldBeWrittenOnlyWhenItSwitches_AndTheChunkMetaShouldSayTheSetAtItsStart()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "10"))], currentSet: new ObservationSetRef("default", "default"));
        DeliverTick(writer, project, tickSeq: 6, BaseTime.AddMilliseconds(100), events: [], currentSet: new ObservationSetRef("default", "Renamed"));
        DeliverTick(writer, project, tickSeq: 7, BaseTime.AddMilliseconds(200), events: [Hit(0, 1, ("a", "11"))], currentSet: new ObservationSetRef("checkout", "Checkout"));
        await fileWriter.WaitForAppendCountAsync(1);
        DeliverTick(writer, project, tickSeq: 12, BaseTime.AddMilliseconds(700), events: [Hit(0, 1, ("a", "12"))]);
        await fileWriter.WaitForAppendCountAsync(2);
        await writer.DisposeAsync();

        var lines = JsonLines.Parse(string.Concat(fileWriter.Appends.Select(append => append.Content)));
        static string? TypeOf(JsonElement line) => line.TryGetProperty("type", out var type) ? type.GetString() : null;
        var metas = lines.Where(line => TypeOf(line) == "meta").ToList();
        Assert.Equal(["default", "checkout"], metas.Select(meta => meta.GetProperty("currentSet").GetProperty("setId").GetString()));

        var switched = Assert.Single(lines, line => TypeOf(line) == "currentSet");
        Assert.Equal(
            (7ul, "checkout", "Checkout", BaseTime.AddMilliseconds(200)),
            (switched.GetProperty("tick").GetUInt64(), switched.GetProperty("setId").GetString(), switched.GetProperty("name").GetString(), switched.GetProperty("at").GetDateTimeOffset()));
        Assert.True(lines.FindIndex(line => TypeOf(line) == "currentSet") < lines.FindIndex(line => TypeOf(line) == null && line.GetProperty("tick").GetUInt64() == 7));
    }

    [Fact]
    public async Task TickCrossingChunkBoundary_ShouldOpenNewChunk_WithoutInterpolationAnchor()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(writer, project, tickSeq: 9, BaseTime, events: [Hit(0, 1, ("a", "10"))]);
        await fileWriter.WaitForAppendCountAsync(1);
        DeliverTick(writer, project, tickSeq: 10, BaseTime.AddMilliseconds(100), events: [Hit(0, 1, ("a", "11"))]);
        await fileWriter.WaitForAppendCountAsync(2);
        await writer.DisposeAsync();

        Assert.Equal(ChunkPath(0, 9), fileWriter.Appends[0].FilePath);
        Assert.Equal(ChunkPath(10, 19), fileWriter.Appends[1].FilePath);

        var secondMeta = JsonLines.Parse(fileWriter.Appends[1].Content)[0];
        Assert.Equal("meta", secondMeta.GetProperty("type").GetString());

        // In the second and later chunks too, the meta has no interpolation anchor and inherits only the origin of the run (startedAt).
        Assert.False(secondMeta.TryGetProperty("tickMs", out _));
        Assert.Equal(BaseTime, secondMeta.GetProperty("startedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task ChunksBeyondRetention_ShouldBeDeletedOldestFirst()
    {
        var (writer, fileWriter, options) = CreateWriter();
        options.SessionTraceLogChunkTicks = 10;
        options.SessionTraceLogRetainedChunks = 2;
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForAppendCountAsync(1);
        DeliverTick(writer, project, tickSeq: 15, BaseTime.AddSeconds(1), events: [Hit(0, 1, ("a", "2"))]);
        await fileWriter.WaitForAppendCountAsync(2);
        DeliverTick(writer, project, tickSeq: 25, BaseTime.AddSeconds(2), events: [Hit(0, 1, ("a", "3"))]);
        await fileWriter.WaitForAppendCountAsync(3);
        await writer.DisposeAsync();

        var deleted = Assert.Single(fileWriter.Deletes);
        Assert.Equal(ChunkPath(0, 9), deleted);
    }

    [Fact]
    public async Task NewRun_ShouldWriteToOwnRunFolder_WithoutDeletingOldChunks()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var firstProcess = CreateProject(BuildMap());
        DeliverTick(writer, firstProcess, tickSeq: 50, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await fileWriter.WaitForAppendCountAsync(1);

        // A debuggee restart = another run. The chunks of the old run are not discarded, and the new run starts writing to its own run folder with a new meta.
        var secondRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var secondRunStart = BaseTime.AddSeconds(10);
        var secondProcess = CreateProject(BuildMap());
        DeliverTick(writer, secondProcess, tickSeq: 3, BaseTime.AddSeconds(10), events: [Hit(0, 1, ("a", "2"))],
            runId: secondRunId, runStartedAt: secondRunStart, processId: 200);
        await fileWriter.WaitForAppendCountAsync(2);
        await writer.DisposeAsync();

        Assert.Empty(fileWriter.Deletes);
        Assert.Equal(ChunkPath(0, 599), fileWriter.Appends[0].FilePath);
        Assert.Equal(ChunkPath(0, 599, secondRunStart, secondRunId), fileWriter.Appends[1].FilePath);

        var secondMeta = JsonLines.Parse(fileWriter.Appends[1].Content)[0];
        Assert.Equal(secondRunId, secondMeta.GetProperty("runId").GetGuid());
        Assert.Equal(200, secondMeta.GetProperty("processId").GetInt32());
        Assert.Equal(BaseTime.AddSeconds(10), secondMeta.GetProperty("startedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task HitForUnknownProjectRuntime_ShouldBeDropped_WithoutOutput()
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        // A hit of a runtime whose activity has never arrived (the output destination cannot be determined).
        var update = new ObservationTickUpdate(processId: 100, RunId, RunStartedAt, tickSeq: 5, BaseTime, [], [Hit(0, 1, ("a", "1"))], [], [], new ExecutionNodeTable());
        update.Activate();
        try
        {
            writer.OnObservationTick(update);
        }
        finally
        {
            update.Deactivate();
        }

        await writer.DisposeAsync();
        Assert.Empty(fileWriter.Appends);
    }

    [Fact]
    public async Task TraceLogOutput_ShouldBeDisabled_WhenObservationConfigurationRootPathIsNull()
    {
        var options = new DebuggerHostOptions { RtdRootPath = null };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Append | SessionFileOperation.Delete);
        var writer = new TraceLogSessionWriter(NullLogger<TraceLogSessionWriter>.Instance, options, fileWriter);

        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());
        DeliverTick(writer, project, tickSeq: 5, BaseTime, events: [Hit(0, 1, ("a", "1"))]);
        await writer.DisposeAsync();

        Assert.Empty(fileWriter.Appends);
    }

    /// <summary>
    /// If the key has a form that leaves the session, the trace-log of that project is not written (a second guard against values that slipped through the registration validation).
    /// The values that point outside are "outside the session" in a temporary folder (the IO is a fake, so nothing is actually written).
    /// </summary>
    [Theory]
    [Trait("Threat", "session-write-path")]
    [InlineData("C:/outside")]
    [InlineData("../../outside")]
    [InlineData("//host/share/outside")]
    public async Task TraceLog_ShouldNotBeWritten_WhenProjectStableKeyLeavesTheSessionDirectory(string projectStableKey)
    {
        var (writer, fileWriter, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var map = new ProjectInstrumentationMapBuilder()
            .WithBuildId(BuildId)
            .WithProjectStableKey(projectStableKey)
            .AddFile("App\\Order.cs", ("Order.Place", 0))
            .AddStatement(fileId: 0, methodId: 0, startLine: 10)
            .Build();

        DeliverTick(writer, CreateProject(map), tickSeq: 5, BaseTime, events: [Hit(statementId: 0, threadId: 7, ("a", "10"))]);
        await writer.DisposeAsync();

        Assert.Empty(fileWriter.Appends);
    }

    private static string ChunkPath(ulong startTick, ulong endTick, DateTimeOffset? runStartedAt = null, Guid? runId = null)
        => Path.Combine(
            Path.GetFullPath("fake-root"), ".rtd", "session",
            "runs", SessionFileLayout.BuildRunDirectoryName(runStartedAt ?? RunStartedAt, runId ?? RunId),
            "projects", "tests", "debuggees", "TestProject", BuildId.ToString("D"), "trace-log",
            $"ticks-{startTick:D6}-{endTick:D6}.jsonl");
}
