using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Session;

/// <summary>Verifies SessionRunManifestWriter: session initialization, the schema of run-info / session-info (the index of runs), idempotency, and room for retry on failure.</summary>
public sealed class SessionRunManifestWriterTests
{
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-08-16T12:00:00+00:00");
    private static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    private static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);

    private static readonly string SessionDirectory = Path.Combine(Path.GetFullPath("fake-root"), ".rtd", "session");

    [Fact]
    public async Task StartAsync_ShouldInitializeSessionDirectory_AndWriteEmptyRunIndex()
    {
        var (writer, fileWriter) = CreateWriter();

        await writer.StartAsync(TestContext.Current.CancellationToken);

        Assert.Equal([SessionDirectory], fileWriter.InitializedDirectories);
        var write = Assert.Single(fileWriter.Writes);
        Assert.Equal(Path.Combine(SessionDirectory, "session-info.json"), write.FilePath);
        using var sessionInfo = JsonDocument.Parse(write.Content);
        Assert.Equal(BaseTime, sessionInfo.RootElement.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Empty(sessionInfo.RootElement.GetProperty("runs").EnumerateArray());
    }

    [Fact]
    public async Task ManifestOutput_ShouldBeDisabled_WhenObservationConfigurationRootPathIsNull()
    {
        var options = new DebuggerHostOptions { RtdRootPath = null };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.InitializeDirectory | SessionFileOperation.Write);
        var writer = new SessionRunManifestWriter(
            NullLogger<SessionRunManifestWriter>.Instance, options, fileWriter, new ManualTimeProvider(BaseTime));

        await writer.StartAsync(TestContext.Current.CancellationToken);
        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);

        Assert.Empty(fileWriter.InitializedDirectories);
        Assert.Empty(fileWriter.Writes);
    }

    [Fact]
    public async Task ProcessRegistration_ShouldWriteRunInfo_AndAddRunToIndex()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        var process = new ObservedProcess(
            processId: 100,
            processName: "TestProcess",
            startTime: RunStartedAt,
            commandLineArgs: "app.dll --fast",
            machineName: "TestMachine",
            runId: RunId,
            userLabel: "batch-7",
            entryAssemblyName: "TestEntry",
            webSocketClientId: Guid.NewGuid());
        await writer.OnProcessRegisteredAsync(process, TestContext.Current.CancellationToken);

        var runDirectoryName = SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId);

        // They are written in the order run-info (detailed metadata) → session-info (index).
        var runInfoWrite = Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("run-info.json", StringComparison.Ordinal));
        Assert.Equal(Path.Combine(SessionDirectory, "runs", runDirectoryName, "run-info.json"), runInfoWrite.FilePath);
        using var runInfo = JsonDocument.Parse(runInfoWrite.Content);
        Assert.Equal(RunId, runInfo.RootElement.GetProperty("runId").GetGuid());
        Assert.Equal(100, runInfo.RootElement.GetProperty("processId").GetInt32());
        Assert.Equal("TestProcess", runInfo.RootElement.GetProperty("processName").GetString());
        Assert.Equal(RunStartedAt, runInfo.RootElement.GetProperty("startedAt").GetDateTimeOffset());
        Assert.Equal("app.dll --fast", runInfo.RootElement.GetProperty("commandLineArgs").GetString());
        Assert.Equal("TestMachine", runInfo.RootElement.GetProperty("machineName").GetString());
        Assert.Equal("TestEntry", runInfo.RootElement.GetProperty("entryAssemblyName").GetString());
        Assert.Equal("batch-7", runInfo.RootElement.GetProperty("userLabel").GetString());

        var indexWrite = fileWriter.Writes.Last(write => write.FilePath.EndsWith("session-info.json", StringComparison.Ordinal));
        using var sessionInfo = JsonDocument.Parse(indexWrite.Content);
        var runEntry = Assert.Single(sessionInfo.RootElement.GetProperty("runs").EnumerateArray());
        Assert.Equal(runDirectoryName, runEntry.GetProperty("directory").GetString());
        Assert.Equal(RunId, runEntry.GetProperty("runId").GetGuid());
        Assert.Equal(100, runEntry.GetProperty("processId").GetInt32());
        Assert.Equal("batch-7", runEntry.GetProperty("userLabel").GetString());
    }

    [Fact]
    public async Task RunInfo_ShouldAlwaysCarryUnrecorded_AndBeRewrittenWhenAMarkIsAdded()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var process = CreateProcess();
        await writer.OnProcessRegisteredAsync(process, TestContext.Current.CancellationToken);

        // Even without marks, the field is written as an empty array (a missing field must not be read as "nothing is unrecorded").
        using (var first = JsonDocument.Parse(LastRunInfo(fileWriter)))
        {
            Assert.Empty(first.RootElement.GetProperty("unrecorded").EnumerateArray());
        }

        var buildId = Guid.Parse("eeeeeeee-0000-4000-8000-000000000009");
        process.TryAddUnrecorded(new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, buildId, null, 42));
        await writer.OnRunInfoChangedAsync(process, TestContext.Current.CancellationToken);

        using var rewritten = JsonDocument.Parse(LastRunInfo(fileWriter));
        var mark = Assert.Single(rewritten.RootElement.GetProperty("unrecorded").EnumerateArray());
        Assert.Equal("projectNotRegistered", mark.GetProperty("reason").GetString());
        Assert.Equal(buildId, mark.GetProperty("buildId").GetGuid());
        Assert.Equal(42ul, mark.GetProperty("firstTick").GetUInt64());

        static string LastRunInfo(RecordingSessionFileWriter fileWriter)
            => fileWriter.Writes.Last(write => write.FilePath.EndsWith("run-info.json", StringComparison.Ordinal)).Content;
    }

    [Fact]
    public async Task RunInfo_ShouldAlwaysCarryEnd_AndSayDisconnectedAfterTheLastReceivedTick()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);
        var process = CreateProcess();
        await writer.OnProcessRegisteredAsync(process, TestContext.Current.CancellationToken);

        // The field is written while running too (a missing field must not be read as "ended normally").
        using (var running = JsonDocument.Parse(LastRunInfo(fileWriter)))
        {
            Assert.Equal("running", running.RootElement.GetProperty("end").GetProperty("state").GetString());
        }

        // For a run disconnected without a notice, what came after the last received tick is unknown.
        process.RecordReceivedTick(42);
        process.MarkEnded();
        await writer.OnRunInfoChangedAsync(process, TestContext.Current.CancellationToken);

        using var ended = JsonDocument.Parse(LastRunInfo(fileWriter));
        var end = ended.RootElement.GetProperty("end");
        Assert.Equal("disconnected", end.GetProperty("state").GetString());
        Assert.Equal(42ul, end.GetProperty("lastTick").GetUInt64());

        static string LastRunInfo(RecordingSessionFileWriter fileWriter)
            => fileWriter.Writes.Last(write => write.FilePath.EndsWith("run-info.json", StringComparison.Ordinal)).Content;
    }

    [Fact]
    public async Task RunInfo_ShouldOmitAbsentRunMetadata()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);

        var runInfoWrite = Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("run-info.json", StringComparison.Ordinal));
        using var runInfo = JsonDocument.Parse(runInfoWrite.Content);

        // For absent metadata (label, entry assembly), the field itself is omitted (an empty string is not copied as a "fact").
        Assert.False(runInfo.RootElement.TryGetProperty("userLabel", out _));
        Assert.False(runInfo.RootElement.TryGetProperty("entryAssemblyName", out _));
    }

    [Fact]
    public async Task Reregistration_ShouldRewriteOnlyRunInfo_WhenRunIdIsUnchanged()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);
        var writeCountAfterFirst = fileWriter.Writes.Count;

        // Reconnect after a brief disconnection = registering again with the same run id. The index does not change, and only run-info is rewritten (the end added by the disconnection disappears).
        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);

        Assert.Equal(writeCountAfterFirst + 1, fileWriter.Writes.Count);
        var rewrite = fileWriter.Writes[^1];
        Assert.EndsWith("run-info.json", rewrite.FilePath, StringComparison.Ordinal);
        using var runInfo = JsonDocument.Parse(rewrite.Content);
        Assert.Equal("running", runInfo.RootElement.GetProperty("end").GetProperty("state").GetString());
    }

    [Fact]
    public async Task SecondRun_ShouldBeAppendedToIndex_KeepingEndedRuns()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);

        // The first run is not removed from the index even if it has ended (retention: all runs in the session remain).
        var secondRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var secondProcess = new ObservedProcessBuilder()
            .WithProcessId(200)
            .WithRunId(secondRunId)
            .WithStartTime(RunStartedAt.AddMinutes(1))
            .Build();
        await writer.OnProcessRegisteredAsync(secondProcess, TestContext.Current.CancellationToken);

        var indexWrite = fileWriter.Writes.Last(write => write.FilePath.EndsWith("session-info.json", StringComparison.Ordinal));
        using var sessionInfo = JsonDocument.Parse(indexWrite.Content);
        var runIds = sessionInfo.RootElement.GetProperty("runs").EnumerateArray()
            .Select(run => run.GetProperty("runId").GetGuid())
            .ToList();
        Assert.Equal(2, runIds.Count);
        Assert.Contains(RunId, runIds);
        Assert.Contains(secondRunId, runIds);
    }

    [Fact]
    public async Task WriteFailure_ShouldLeaveRunUnknown_SoNextRegistrationRetries()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        fileWriter.FailNext(SessionFileOperation.Write);
        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(fileWriter.Writes, write => write.FilePath.EndsWith("run-info.json", StringComparison.Ordinal));

        // The next registration of the same run (reconnect after a brief disconnection) is the chance to retry.
        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);
        Assert.Single(fileWriter.Writes, write => write.FilePath.EndsWith("run-info.json", StringComparison.Ordinal));
    }

    /// <summary>A run-info and index that could not be written are rewritten at the registration of another run too (even if the same run does not reconnect, AI does not miss the run in the index).</summary>
    [Fact]
    public async Task UnwrittenRun_ShouldBeRetried_OnAnotherRunsRegistration()
    {
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(TestContext.Current.CancellationToken);

        fileWriter.FailNext(SessionFileOperation.Write);
        await writer.OnProcessRegisteredAsync(CreateProcess(), TestContext.Current.CancellationToken);

        var secondRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        await writer.OnProcessRegisteredAsync(
            new ObservedProcessBuilder().WithProcessId(200).WithRunId(secondRunId).WithStartTime(RunStartedAt.AddSeconds(5)).Build(),
            TestContext.Current.CancellationToken);

        var index = fileWriter.Writes.Last(write => write.FilePath.EndsWith("session-info.json", StringComparison.Ordinal));
        using var document = JsonDocument.Parse(index.Content);
        Assert.Equal(
            [RunId, secondRunId],
            document.RootElement.GetProperty("runs").EnumerateArray().Select(run => run.GetProperty("runId").GetGuid()).Order());
    }

    /// <summary>After the stop, rewrites that arrive fire-and-forget (disconnection, marks) are not written either. No file is written after the debugger has stopped.</summary>
    [Fact]
    public async Task Stop_ShouldWaitForTheWriteInProgress_AndWriteNothingAfterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        var (writer, fileWriter) = CreateWriter();
        await writer.StartAsync(ct);
        var process = CreateProcess();
        await writer.OnProcessRegisteredAsync(process, ct);
        var writesBeforeStop = fileWriter.Writes.Count;

        fileWriter.BlockNext(SessionFileOperation.Write);
        var inProgress = writer.OnRunInfoChangedAsync(process, ct);
        await fileWriter.WaitForBlockedWriterAsync();

        var stop = writer.StopAsync();
        Assert.False(stop.IsCompleted, "Stop must wait for the write in progress.");
        fileWriter.ReleaseBlocked();
        await inProgress;
        await stop;
        var writesAtStop = fileWriter.Writes.Count;
        Assert.True(writesAtStop > writesBeforeStop);

        await writer.OnRunInfoChangedAsync(process, ct);
        await writer.OnProcessRegisteredAsync(process, ct);
        Assert.Equal(writesAtStop, fileWriter.Writes.Count);
    }

    private static (SessionRunManifestWriter Writer, RecordingSessionFileWriter FileWriter) CreateWriter()
    {
        var options = new DebuggerHostOptions { RtdRootPath = "fake-root" };
        var fileWriter = new RecordingSessionFileWriter(SessionFileOperation.InitializeDirectory | SessionFileOperation.Write);
        var writer = new SessionRunManifestWriter(
            NullLogger<SessionRunManifestWriter>.Instance, options, fileWriter, new ManualTimeProvider(BaseTime));
        return (writer, fileWriter);
    }

    private static ObservedProcess CreateProcess()
        => new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithRunId(RunId)
            .WithStartTime(RunStartedAt)
            .Build();
}
