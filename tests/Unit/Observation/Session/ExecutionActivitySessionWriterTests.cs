using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>Verifies the lifecycle and the JSONL schema of ExecutionActivitySessionWriter. IO and time are replaced with fakes, and it is pinned without real-time sleep.</summary>
/// <remarks>Initializing the session directory and session-info / run-info are the responsibility of SessionRunManifestWriter (SessionRunManifestWriterTests).</remarks>
public sealed class ExecutionActivitySessionWriterTests
{
    private const string ProjectStableKey = "tests/debuggees/TestProject";

    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-08-16T12:00:00+00:00");

    // The run id is an assumed value of what the debuggee assigns at startup. One default run (= the default process launch) is prepared.
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);

    [Fact]
    public async Task StartAsync_ShouldNotTouchSessionDirectory()
    {
        var (writer, fileWriter, _, _) = CreateWriter();

        await writer.StartAsync(TestContext.Current.CancellationToken);

        // Initialization and session-info are the responsibility of the manifest writer. This writer writes nothing until a tick arrives.
        Assert.Empty(fileWriter.InitializedDirectories);
        Assert.Empty(fileWriter.Writes);

        await writer.DisposeAsync();
    }

    [Fact]
    public async Task SessionOutput_ShouldBeDisabled_WhenObservationConfigurationRootPathIsNull()
    {
        var options = new DebuggerHostOptions { RtdRootPath = null };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Write);
        var writer = new ExecutionActivitySessionWriter(
            NullLogger<ExecutionActivitySessionWriter>.Instance, options, fileWriter, new ManualTimeProvider(BaseTime));

        await writer.StartAsync(TestContext.Current.CancellationToken);
        var project = CreateProject(BuildMap());
        project.RecordActivityHit(fileId: 0, statementId: 0, methodId: 0, tickSeq: 5);
        DeliverTick(writer, project, tickSeq: 5, BaseTime);
        await writer.DisposeAsync();

        Assert.Empty(fileWriter.InitializedDirectories);
        Assert.Empty(fileWriter.Writes);
    }

    [Fact]
    public async Task FirstTick_ShouldWriteSnapshot_WithResolvedPositionsAndSessionInfo()
    {
        var (writer, fileWriter, _, sessionDirectory) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(fileId: 0, statementId: 0, methodId: 0, tickSeq: 5);
        project.RecordActivityHit(fileId: 0, statementId: 2, methodId: 1, tickSeq: 7);
        DeliverTick(writer, project, tickSeq: 7, BaseTime);

        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        var activityWrite = Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));
        Assert.Equal(
            Path.Combine(
                sessionDirectory,
                "runs",
                SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId),
                "projects", "tests", "debuggees", "TestProject", project.BuildId.ToString("D"), "execution-activity.jsonl"),
            activityWrite.FilePath);

        var lines = JsonLines.Parse(activityWrite.Content);

        // The first line is meta. At the first tick, tickMs cannot be measured yet, so it is not output.
        Assert.Equal("meta", lines[0].GetProperty("type").GetString());
        Assert.Equal(ProjectStableKey, lines[0].GetProperty("project").GetString());
        Assert.Equal(RunId, lines[0].GetProperty("runId").GetGuid());
        Assert.Equal(100, lines[0].GetProperty("processId").GetInt32());
        Assert.Equal(7ul, lines[0].GetProperty("tickSeq").GetUInt64());
        Assert.Equal(BaseTime, lines[0].GetProperty("tickAt").GetDateTimeOffset());
        Assert.Equal(BaseTime, lines[0].GetProperty("startedAt").GetDateTimeOffset());
        Assert.False(lines[0].TryGetProperty("tickMs", out _));

        // The order is method totals → stmt details. Path separators are normalized to `/`.
        Assert.Equal("method", lines[1].GetProperty("type").GetString());
        Assert.Equal("App/Order.cs", lines[1].GetProperty("file").GetString());
        Assert.Equal("Order.Place", lines[1].GetProperty("method").GetString());
        Assert.Equal(5ul, lines[1].GetProperty("lastTick").GetUInt64());
        Assert.Equal("method", lines[2].GetProperty("type").GetString());
        Assert.Equal("Order.Cancel", lines[2].GetProperty("method").GetString());
        Assert.Equal(7ul, lines[2].GetProperty("lastTick").GetUInt64());

        Assert.Equal("stmt", lines[3].GetProperty("type").GetString());
        Assert.Equal("App/Order.cs", lines[3].GetProperty("file").GetString());
        Assert.Equal(10, lines[3].GetProperty("line").GetInt32());
        Assert.Equal("Order.Place", lines[3].GetProperty("method").GetString());
        Assert.Equal(0, lines[3].GetProperty("stmtId").GetInt32());
        Assert.Equal(5ul, lines[3].GetProperty("lastTick").GetUInt64());
        Assert.Equal("stmt", lines[4].GetProperty("type").GetString());
        Assert.Equal(20, lines[4].GetProperty("line").GetInt32());
        Assert.Equal(2, lines[4].GetProperty("stmtId").GetInt32());
        Assert.Equal(5, lines.Count);
    }

    [Fact]
    public async Task SecondWrite_ShouldMeasureTickMs_FromTickTimestamps()
    {
        var (writer, fileWriter, timeProvider, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(0, 0, 0, tickSeq: 10);
        DeliverTick(writer, project, tickSeq: 10, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);

        timeProvider.Advance(TimeSpan.FromSeconds(2));
        project.RecordActivityHit(0, 1, 0, tickSeq: 20);
        DeliverTick(writer, project, tickSeq: 20, BaseTime.AddMilliseconds(1000));
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        var lastActivity = fileWriter.Writes.Last(write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));
        var meta = JsonLines.Parse(lastActivity.Content)[0];

        // (1000ms elapsed) / (tickSeq difference 10) = 100ms/tick.
        Assert.Equal(100.0, meta.GetProperty("tickMs").GetDouble());
        Assert.Equal(BaseTime, meta.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal(BaseTime.AddMilliseconds(1000), meta.GetProperty("tickAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Tick_ShouldNotRewrite_WhenWithinWriteInterval()
    {
        var (writer, fileWriter, timeProvider, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(0, 0, 0, tickSeq: 1);
        DeliverTick(writer, project, tickSeq: 1, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);

        // Within the interval (1s), it is not rewritten even if there are new hits.
        timeProvider.Advance(TimeSpan.FromMilliseconds(200));
        project.RecordActivityHit(0, 1, 0, tickSeq: 3);
        DeliverTick(writer, project, tickSeq: 3, BaseTime.AddMilliseconds(200));

        // It is written at the next tick after the interval has elapsed.
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        project.RecordActivityHit(0, 2, 1, tickSeq: 13);
        DeliverTick(writer, project, tickSeq: 13, BaseTime.AddMilliseconds(1300));
        await writer.DisposeAsync();

        Assert.Equal(2, fileWriter.Writes.Count(write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Tick_ShouldNotRewrite_WhenThereAreNoNewHits()
    {
        var (writer, fileWriter, timeProvider, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(0, 0, 0, tickSeq: 1);
        DeliverTick(writer, project, tickSeq: 1, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);

        // Even past the interval, it is not rewritten if the last hit has not moved.
        timeProvider.Advance(TimeSpan.FromSeconds(5));
        DeliverTick(writer, project, tickSeq: 51, BaseTime.AddSeconds(5));
        await writer.DisposeAsync();

        Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Project_ShouldBeWrittenUnderItsBuild_WhenProjectStableKeyIsEmpty()
    {
        var (writer, fileWriter, _, sessionDirectory) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        // A project without a key (outside `.rtd/`) can also be written, because its folder is decided by its identity (run × BuildId). The meta has no Key (project) field.
        var map = BuildMap(projectStableKey: string.Empty);
        var project = CreateProject(map);
        project.RecordActivityHit(0, 0, 0, tickSeq: 5);
        DeliverTick(writer, project, tickSeq: 5, BaseTime);
        await writer.DisposeAsync();

        var write = Assert.Single(fileWriter.Writes);
        Assert.Equal(
            Path.Combine(sessionDirectory, "runs", SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId), "projects", "_unkeyed", map.BuildId.ToString("D"), "execution-activity.jsonl"),
            write.FilePath);
        var meta = JsonLines.Parse(write.Content)[0];
        Assert.False(meta.TryGetProperty("project", out _));
        Assert.Equal(map.BuildId, meta.GetProperty("buildId").GetGuid());
    }

    [Fact]
    public async Task NewRun_ShouldWriteToOwnRunFolder_KeepingBothRecords()
    {
        var (writer, fileWriter, timeProvider, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var firstProcess = CreateProject(BuildMap());
        firstProcess.RecordActivityHit(0, 0, 0, tickSeq: 50);
        DeliverTick(writer, firstProcess, tickSeq: 50, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);

        // A debuggee restart = another run. The writer is not replaced, and the new run writes to its own run folder (the records of the old run are intact).
        timeProvider.Advance(TimeSpan.FromSeconds(10));
        var restartTime = BaseTime.AddSeconds(10);
        var secondRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var secondProcess = CreateProject(BuildMap());
        secondProcess.RecordActivityHit(0, 0, 0, tickSeq: 3);
        DeliverTick(writer, secondProcess, tickSeq: 3, restartTime, secondRunId, runStartedAt: restartTime, processId: 200);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        var activityWrites = fileWriter.Writes
            .Where(write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(2, activityWrites.Count);
        Assert.Contains(SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId), activityWrites[0].FilePath);
        Assert.Contains(SessionFileLayout.BuildRunDirectoryName(restartTime, secondRunId), activityWrites[1].FilePath);

        var secondMeta = JsonLines.Parse(activityWrites[1].Content)[0];
        Assert.Equal(secondRunId, secondMeta.GetProperty("runId").GetGuid());
        Assert.Equal(200, secondMeta.GetProperty("processId").GetInt32());
        Assert.Equal(3ul, secondMeta.GetProperty("tickSeq").GetUInt64());
        Assert.Equal(restartTime, secondMeta.GetProperty("startedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task NonAsciiFilePath_ShouldNotBeEscapedInOutput()
    {
        var (writer, fileWriter, _, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var map = BuildMap(secondFileRelativePath: @"画面\メイン.cs");
        var project = CreateProject(map);
        project.RecordActivityHit(fileId: 1, statementId: 3, methodId: 0, tickSeq: 5);
        DeliverTick(writer, project, tickSeq: 5, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        var activityWrite = Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));
        Assert.Contains("画面/メイン.cs", activityWrite.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u", activityWrite.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DisposeAsync_ShouldDrainInFlightWrite_AndIgnoreLaterTicks()
    {
        var (writer, fileWriter, _, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(0, 0, 0, tickSeq: 5);

        fileWriter.BlockNext(SessionFileOperation.Write);
        DeliverTick(writer, project, tickSeq: 5, BaseTime);
        await fileWriter.WaitForBlockedWriterAsync();

        var disposeTask = writer.DisposeAsync().AsTask();
        Assert.False(disposeTask.IsCompleted);

        fileWriter.ReleaseBlocked();
        await disposeTask;
        Assert.Contains(fileWriter.Writes, write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));

        var writeCountAfterDispose = fileWriter.Writes.Count;
        project.RecordActivityHit(0, 1, 0, tickSeq: 6);
        DeliverTick(writer, project, tickSeq: 6, BaseTime.AddSeconds(1));
        Assert.Equal(writeCountAfterDispose, fileWriter.Writes.Count);
    }

    [Fact]
    public async Task Ticks_ShouldCoalesceIntoSingleNewestSnapshot_DuringSlowWrite()
    {
        var (writer, fileWriter, timeProvider, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(0, 0, 0, tickSeq: 10);

        // The following ticks arrive while the first write is held.
        fileWriter.BlockNext(SessionFileOperation.Write);
        DeliverTick(writer, project, tickSeq: 10, BaseTime);
        await fileWriter.WaitForBlockedWriterAsync();

        // 3 ticks of new facts arrive across the interval (if an independent Task were created per write, 3 writes would run in parallel and the order would not be guaranteed).
        for (var i = 1; i <= 3; i++)
        {
            timeProvider.Advance(TimeSpan.FromSeconds(2));
            var tickSeq = (ulong)(10 + (i * 10));
            project.RecordActivityHit(0, 1, 0, tickSeq);
            DeliverTick(writer, project, tickSeq, BaseTime.AddSeconds(2 * i));
        }

        fileWriter.ReleaseBlocked();
        await writer.DisposeAsync();

        var activityWrites = fileWriter.Writes
            .Where(write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal))
            .ToList();

        // Only the first one that was held and the newest one folded together. Intermediate snapshots do not appear on disk, and the newest is what remains at the end.
        Assert.Equal(2, activityWrites.Count);
        Assert.Equal(10ul, JsonLines.Parse(activityWrites[0].Content)[0].GetProperty("tickSeq").GetUInt64());
        Assert.Equal(40ul, JsonLines.Parse(activityWrites[^1].Content)[0].GetProperty("tickSeq").GetUInt64());
    }

    [Fact]
    public async Task TransientWriteFailure_ShouldBeRetried_OnNextTickWithoutNewHits()
    {
        var (writer, fileWriter, timeProvider, _) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(0, 0, 0, tickSeq: 5);

        fileWriter.FailNext(SessionFileOperation.Write);
        DeliverTick(writer, project, tickSeq: 5, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(fileWriter.Writes, write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));

        // The written position advances only after the IO succeeds, so the same facts are rewritten at the next tick even without new hits.
        timeProvider.Advance(TimeSpan.FromSeconds(2));
        DeliverTick(writer, project, tickSeq: 6, BaseTime.AddSeconds(2));
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        var activityWrite = Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("execution-activity.jsonl", StringComparison.Ordinal));
        Assert.Equal(5ul, JsonLines.Parse(activityWrite.Content)[^1].GetProperty("lastTick").GetUInt64());
    }

    /// <summary>
    /// If the key has a form that leaves the session, that project is not written (a second guard against values that slipped through the registration validation).
    /// A regular project of the same run is written (positive control).
    /// </summary>
    [Theory]
    [Trait("Threat", "session-write-path")]
    [InlineData("C:/outside")]
    [InlineData("../../outside")]
    [InlineData("//host/share/outside")]
    public async Task Project_ShouldNotBeWritten_WhenProjectStableKeyLeavesTheSessionDirectory(string projectStableKey)
    {
        var (writer, fileWriter, _, sessionDirectory) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var outside = CreateProject(BuildMap(projectStableKey));
        outside.RecordActivityHit(fileId: 0, statementId: 0, methodId: 0, tickSeq: 5);
        DeliverTick(writer, outside, tickSeq: 5, BaseTime);
        var regular = CreateProject(BuildMap());
        regular.RecordActivityHit(fileId: 0, statementId: 0, methodId: 0, tickSeq: 6);
        DeliverTick(writer, regular, tickSeq: 6, BaseTime);
        await writer.WaitForPendingWritesAsync(TestContext.Current.CancellationToken);
        await writer.DisposeAsync();

        var write = Assert.Single(fileWriter.Writes);
        Assert.StartsWith(sessionDirectory + Path.DirectorySeparatorChar, write.FilePath, StringComparison.Ordinal);
        Assert.Contains(Path.Combine("tests", "debuggees", "TestProject"), write.FilePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriterLoopThatStops_ShouldMarkTheProjectItCouldNotWrite_AndProjectsInLaterTicks()
    {
        var reporter = new CapturingGapReporter();
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root" };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Write);
        // The logs in the 2 catches that receive the write failure throw one after the other, and the exception escapes the loop and the loop stops.
        var writer = new ExecutionActivitySessionWriter(
            new FailingLogger<ExecutionActivitySessionWriter>(LogLevel.Warning, failures: 2), options, fileWriter, new ManualTimeProvider(BaseTime), reporter);
        await writer.StartAsync(TestContext.Current.CancellationToken);
        fileWriter.FailNext(SessionFileOperation.Write);

        var project = CreateProject(BuildMap());
        project.RecordActivityHit(fileId: 0, statementId: 0, methodId: 0, tickSeq: 5);
        DeliverTick(writer, project, tickSeq: 5, BaseTime);
        await reporter.WaitForReportCountAsync(1);

        // A project that carried a tick after the stop also becomes a mark, because its file is not updated (once per project).
        var later = CreateProject(BuildMap("tests/debuggees/Later"));
        later.RecordActivityHit(fileId: 0, statementId: 0, methodId: 0, tickSeq: 6);
        DeliverTick(writer, later, tickSeq: 6, BaseTime);
        DeliverTick(writer, later, tickSeq: 7, BaseTime);
        await writer.DisposeAsync();

        Assert.Equal(
            [(RunId, project.BuildId), (RunId, later.BuildId)],
            reporter.Reports.Select(report => (report.RunId, report.BuildId ?? Guid.Empty)).ToArray());
        Assert.Empty(fileWriter.Writes);
    }

    private static (ExecutionActivitySessionWriter Writer, RecordingSessionFileWriter FileWriter, ManualTimeProvider TimeProvider, string SessionDirectory) CreateWriter()
    {
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root" };
        var sessionDirectory = Path.Combine(Path.GetFullPath("fake-root"), ".rtd", "session");
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.Write);
        var timeProvider = new ManualTimeProvider(BaseTime);
        var writer = new ExecutionActivitySessionWriter(
            NullLogger<ExecutionActivitySessionWriter>.Instance, options, fileWriter, timeProvider);
        return (writer, fileWriter, timeProvider, sessionDirectory);
    }

    /// <summary>File0 "App\Order.cs": Order.Place(line10 stmt0, line12 stmt1) / Order.Cancel(line20 stmt2). File1 "Ui\Main.cs": Main.Draw(line5 stmt3).</summary>
    private static ProjectInstrumentationMap BuildMap(
        string? projectStableKey = null,
        string secondFileRelativePath = @"Ui\Main.cs")
        => new ProjectInstrumentationMapBuilder()
            .WithProjectStableKey(projectStableKey ?? ProjectStableKey)
            .AddFile("App\\Order.cs", ("Order.Place", 0), ("Order.Cancel", 2))
            .AddFile(secondFileRelativePath, ("Main.Draw", 3))
            .AddStatement(fileId: 0, methodId: 0, startLine: 10)
            .AddStatement(fileId: 0, methodId: 0, startLine: 12)
            .AddStatement(fileId: 0, methodId: 1, startLine: 20)
            .AddStatement(fileId: 1, methodId: 0, startLine: 5)
            .Build();

    private static ObservedProject CreateProject(ProjectInstrumentationMap map)
        => new(map.BuildId, "TestProject", projectRootPath: "", map,
            ObservedProcessBuilder.DefaultFlightRecorderRetention);

    /// <summary>Delivers one tick with the default run (RunId / RunStartedAt). Only the tests that try run boundaries specify the run.</summary>
    private static void DeliverTick(
        ExecutionActivitySessionWriter writer,
        ObservedProject project,
        ulong tickSeq,
        DateTimeOffset timestamp,
        Guid? runId = null,
        DateTimeOffset? runStartedAt = null,
        int processId = 100)
        => ObservationTickDelivery.Deliver(
            writer.OnObservationTick, project, tickSeq, timestamp, runId ?? RunId, runStartedAt ?? RunStartedAt, processId: processId);

}
