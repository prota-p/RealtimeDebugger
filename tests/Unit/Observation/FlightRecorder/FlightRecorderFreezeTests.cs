using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.FlightRecorder.FlightRecorderFreezeHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>Verifies Freeze (materializing a Recording). IO is replaced with a fake store, and the tests pin the timeline schema, the serialization of trace-log from the Layer 2 ring, gaps, and recording-info.</summary>
public sealed class FlightRecorderFreezeTests
{
    private static ulong[] TickRangeOf(JsonElement element)
        => [.. element.GetProperty("tickRange").EnumerateArray().Select(tick => tick.GetUInt64())];
    // ---- execution-timeline ----

    [Fact]
    public async Task Freeze_ShouldWriteStatementMajorTimeline_WithBaselineFusion()
    {
        var (service, store, project) = CreateService(flightRecorderRingTicks: 2);
        RecordDiff(project, tickSeq: 10, 0, 2);
        RecordDiff(project, tickSeq: 11, 0);
        RecordDiff(project, tickSeq: 12, 1);

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        Assert.NotNull(recordingDirectory);
        var timeline = store.Written[Path.Combine(RunProjectDirectory(recordingDirectory!), "execution-timeline.jsonl")];
        var lines = JsonLines.Parse(timeline);

        // meta: the range is inside the ring (tick 10 has already been evicted and is on the Baseline side).
        Assert.Equal("meta", lines[0].GetProperty("type").GetString());
        Assert.Equal(ProjectStableKey, lines[0].GetProperty("project").GetString());
        Assert.Equal(RunId, lines[0].GetProperty("runId").GetGuid());
        Assert.Equal(100, lines[0].GetProperty("processId").GetInt32());
        Assert.Equal([11ul, 12ul], lines[0].GetProperty("tickRange").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());

        // The tick → wall-clock time mapping (a sparse sequence of only the recorded ticks inside the ring). It has no interpolation anchor (tickMs).
        Assert.Equal("tick", lines[1].GetProperty("type").GetString());
        Assert.Equal(11ul, lines[1].GetProperty("tick").GetUInt64());
        Assert.Equal(BaseTime.AddMilliseconds(1100), lines[1].GetProperty("at").GetDateTimeOffset());
        Assert.Equal(12ul, lines[2].GetProperty("tick").GetUInt64());
        Assert.Equal(BaseTime.AddMilliseconds(1200), lines[2].GetProperty("at").GetDateTimeOffset());

        // method summary: Place is Baseline(stmt0 at tick10) + in range [11(stmt0), 12(stmt1)]. Cancel is Baseline only (no hits in range).
        Assert.Equal("method", lines[3].GetProperty("type").GetString());
        Assert.Equal("App/Order.cs", lines[3].GetProperty("file").GetString());
        Assert.Equal("Order.Place", lines[3].GetProperty("method").GetString());
        Assert.Equal(10ul, lines[3].GetProperty("lastTickBefore").GetUInt64());
        Assert.Equal([11ul, 12ul], lines[3].GetProperty("ticks").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());
        Assert.Equal("Order.Cancel", lines[4].GetProperty("method").GetString());
        Assert.Equal(10ul, lines[4].GetProperty("lastTickBefore").GetUInt64());
        Assert.Empty(lines[4].GetProperty("ticks").EnumerateArray());

        // stmt details: ordered by source line. stmt0 = Baseline 10 + ticks[11], stmt1 = Baseline 0 + ticks[12], stmt2 = Baseline 10 + empty ticks.
        Assert.Equal("stmt", lines[5].GetProperty("type").GetString());
        Assert.Equal(0, lines[5].GetProperty("stmtId").GetInt32());
        Assert.Equal(10, lines[5].GetProperty("line").GetInt32());
        Assert.Equal(10ul, lines[5].GetProperty("lastTickBefore").GetUInt64());
        Assert.Equal([11ul], lines[5].GetProperty("ticks").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());
        Assert.Equal(1, lines[6].GetProperty("stmtId").GetInt32());
        Assert.Equal(0ul, lines[6].GetProperty("lastTickBefore").GetUInt64());
        Assert.Equal([12ul], lines[6].GetProperty("ticks").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());
        Assert.Equal(2, lines[7].GetProperty("stmtId").GetInt32());
        Assert.Equal(10ul, lines[7].GetProperty("lastTickBefore").GetUInt64());
        Assert.Empty(lines[7].GetProperty("ticks").EnumerateArray());
        Assert.Equal(8, lines.Count);
    }

    // ---- trace-log (serialization of the Layer 2 ring) ----

    [Fact]
    public async Task Freeze_ShouldSerializeTraceTickRecords_InTickOrder_WithSessionRowShapes()
    {
        var (service, store, project) = CreateService(flightRecorderRingTicks: 2);
        RecordDiff(project, tickSeq: 10, 0);
        RecordTrace(project, tickSeq: 10, events: [Hit(project, statementId: 0, "0")]);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "1")]);
        RecordDiff(project, tickSeq: 12, 1);
        RecordTrace(
            project,
            tickSeq: 12,
            events: [Hit(project, statementId: 1, "2"), new WaitStartEntry(project.BuildId, StatementId: 1, ThreadId: 7, TickAt(12), LimitMs: 300, Seq: 9)],
            sourceLosses: [ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 11, toTickSeq: 12, count: 4, firstSeq: 10)],
            held: HeldLists.Of(HeldLists.Thread(statementId: 1, threadId: 7, TickAt(12), startSeq: 9, limitMs: 300)));

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        var lines = JsonLines.Parse(store.Written[Path.Combine(RunProjectDirectory(recordingDirectory!), "trace-log.jsonl")]);

        // meta: the range is [11,12], the same as Layer 1. Tick 10 is outside the window in both layers (subordinate to the eviction of Layer 1), so it is not in gaps.
        Assert.Equal("meta", lines[0].GetProperty("type").GetString());
        Assert.Equal([11ul, 12ul], TickRangeOf(lines[0]));
        Assert.Empty(lines[0].GetProperty("gaps").EnumerateArray());
        Assert.Equal(ProjectStableKey, lines[0].GetProperty("project").GetString());
        Assert.Equal(RunId, lines[0].GetProperty("runId").GetGuid());
        Assert.Equal(100, lines[0].GetProperty("processId").GetInt32());
        Assert.Equal(BaseTime.AddMinutes(10), lines[0].GetProperty("frozenAt").GetDateTimeOffset());
        Assert.False(lines[0].TryGetProperty("sourceChunks", out _));

        // The lines have the same form as the trace-log of the session (locations resolved, values as an array of value trees). For each tick the order is trace events (in number order) → held → lost.
        Assert.Equal(11ul, lines[1].GetProperty("tick").GetUInt64());
        Assert.Equal("App/Order.cs", lines[1].GetProperty("file").GetString());
        Assert.Equal(10, lines[1].GetProperty("line").GetInt32());
        Assert.Equal("Order.Place", lines[1].GetProperty("method").GetString());
        var value = Assert.Single(lines[1].GetProperty("locals").EnumerateArray());
        Assert.Equal("a", value.GetProperty("name").GetString());
        Assert.Equal("System.Int32", value.GetProperty("type").GetString());
        Assert.Equal("primitive", value.GetProperty("kind").GetString());
        Assert.Equal("1", value.GetProperty("summary").GetString());
        Assert.Equal(BaseTime.AddMilliseconds(500), lines[1].GetProperty("at").GetDateTimeOffset());
        Assert.Equal(12ul, lines[2].GetProperty("tick").GetUInt64());
        Assert.Equal("2", Assert.Single(lines[2].GetProperty("locals").EnumerateArray()).GetProperty("summary").GetString());
        Assert.Equal("waitStart", lines[3].GetProperty("type").GetString());
        Assert.Equal((12ul, 9ul, 300), (lines[3].GetProperty("tick").GetUInt64(), lines[3].GetProperty("seq").GetUInt64(), lines[3].GetProperty("limitMs").GetInt32()));
        Assert.Equal(BaseTime.AddMilliseconds(1200), lines[3].GetProperty("at").GetDateTimeOffset());
        Assert.Equal("held", lines[4].GetProperty("type").GetString());
        Assert.Equal(9ul, Assert.Single(lines[4].GetProperty("threads").EnumerateArray()).GetProperty("startSeq").GetUInt64());
        Assert.Equal("lost", lines[5].GetProperty("type").GetString());
        Assert.Equal("source", lines[5].GetProperty("origin").GetString());
        Assert.Equal("eventBuffer", lines[5].GetProperty("reason").GetString());
        Assert.Equal(4, lines[5].GetProperty("count").GetInt64());
        Assert.Equal(10ul, lines[5].GetProperty("firstSeq").GetUInt64());
        Assert.Equal(6, lines.Count);
    }

    [Fact]
    public async Task Freeze_ShouldRecordGap_WhenLayer2WasEvictedInsideLayer1Window()
    {
        // Sets the memory limit of Layer 2 to "one record" (measured with a hit whose value even has the same number of characters), to create a state where the records of ticks 11 and 12 are evicted inside the window [11,13].
        var probe = CreateService();
        RecordTrace(probe.Project, tickSeq: 1, events: [Hit(probe.Project, statementId: 0, "x")]);
        var oneRecordBytes = probe.Project.FlightRecorder.TraceBytes;

        var (service, store, project) = CreateService(flightRecorderRingTicks: 8, traceMemoryLimitBytes: oneRecordBytes);
        foreach (var tick in new ulong[] { 11, 12, 13 })
        {
            RecordDiff(project, tick, 0);
            RecordTrace(project, tick, events: [Hit(project, statementId: 0, "v")]);
        }

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        var lines = JsonLines.Parse(store.Written[Path.Combine(RunProjectDirectory(recordingDirectory!), "trace-log.jsonl")]);
        Assert.Equal([11ul, 13ul], TickRangeOf(lines[0]));
        var gap = Assert.Single(lines[0].GetProperty("gaps").EnumerateArray());
        Assert.Equal([11ul, 12ul], gap.EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());
        Assert.Equal(13ul, Assert.Single(lines.Skip(1)).GetProperty("tick").GetUInt64());
    }

    [Fact]
    public async Task Freeze_ShouldExtendTickRange_WhenLayer2RecordedAfterTheLastActivityDiff()
    {
        var (service, store, project) = CreateService();
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "1")]);

        // A tick with only the end of a wait, without execution (a Resume edit). There is no Layer 1 diff, but it is included in the range of the Recording.
        RecordTrace(
            project,
            tickSeq: 12,
            events: [new WaitEndEntry(project.BuildId, StatementId: 0, ThreadId: 7, TickAt(12), WaitEndReason.Resume, WaitedMs: 40, LimitMs: null)]);

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        var projectDirectory = RunProjectDirectory(recordingDirectory!);
        var traceLog = JsonLines.Parse(store.Written[Path.Combine(projectDirectory, "trace-log.jsonl")]);
        var timeline = JsonLines.Parse(store.Written[Path.Combine(projectDirectory, "execution-timeline.jsonl")]);
        using var info = JsonDocument.Parse(store.Written[Path.Combine(recordingDirectory!, "recording-info.json")]);

        // The range is the same [11,12] in both files and the manifest. The line of the wait end stays in the Recording.
        Assert.Equal([11ul, 12ul], TickRangeOf(traceLog[0]));
        Assert.Equal([11ul, 12ul], TickRangeOf(timeline[0]));
        Assert.Equal(
            [11ul, 12ul],
            TickRangeOf(info.RootElement.GetProperty("runs")[0].GetProperty("projects")[0]));
        // Tick 12 has no execution and so no tick line in the timeline; trace-log holds the wall-clock time of that tick in a tick line (it is not written for tick 11, which has execution).
        Assert.Equal(["meta", "hit", "tick", "waitEnd"], traceLog.Select(line => line.TryGetProperty("type", out var type) ? type.GetString() : "hit"));
        Assert.Equal(12ul, traceLog[2].GetProperty("tick").GetUInt64());
        Assert.Equal("resume", traceLog[3].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Freeze_ShouldWriteMetaOnly_WhenLayer2HasNoRecordsInWindow()
    {
        var (service, store, project) = CreateService();
        RecordDiff(project, tickSeq: 11, 0);

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        // No Layer 2 record = "there were no hits", not a loss. Only meta, and gaps is also empty.
        var meta = Assert.Single(JsonLines.Parse(store.Written[Path.Combine(RunProjectDirectory(recordingDirectory!), "trace-log.jsonl")]));
        Assert.Equal([11ul, 11ul], TickRangeOf(meta));
        Assert.Empty(meta.GetProperty("gaps").EnumerateArray());
    }

    // ---- recording-info and lifecycle ----

    [Fact]
    public async Task Freeze_ShouldWriteRecordingInfo_WithNoteAndRuns()
    {
        var (service, store, project) = CreateService();
        RecordDiff(project, tickSeq: 11, 0);

        var recordingDirectory = (await service.FreezeAsync(note: "画面がカクついた直後", TestContext.Current.CancellationToken))?.RecordingDirectory;

        Assert.StartsWith(
            Path.Combine(Path.GetFullPath(RtdRoot), ".rtd", "recordings"),
            recordingDirectory!,
            StringComparison.OrdinalIgnoreCase);
        using var info = JsonDocument.Parse(store.Written[Path.Combine(recordingDirectory!, "recording-info.json")]);
        Assert.Equal("画面がカクついた直後", info.RootElement.GetProperty("note").GetString());

        var runDirectoryName = SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId);
        var runInfo = Assert.Single(info.RootElement.GetProperty("runs").EnumerateArray());
        Assert.Equal(runDirectoryName, runInfo.GetProperty("directory").GetString());
        Assert.Equal(RunId, runInfo.GetProperty("runId").GetGuid());
        Assert.Equal(100, runInfo.GetProperty("processId").GetInt32());
        Assert.Equal(RunStartedAt, runInfo.GetProperty("startedAt").GetDateTimeOffset());
        var projectInfo = Assert.Single(runInfo.GetProperty("projects").EnumerateArray());
        Assert.Equal(ProjectStableKey, projectInfo.GetProperty("project").GetString());
        Assert.Equal(("TestProject", ProjectBuildId), (projectInfo.GetProperty("name").GetString(), projectInfo.GetProperty("buildId").GetGuid()));
        Assert.Equal($"projects/{ProjectStableKey}/{ProjectBuildId:D}", projectInfo.GetProperty("directory").GetString());
        Assert.Equal([11ul, 11ul], projectInfo.GetProperty("tickRange").EnumerateArray().Select(tick => tick.GetUInt64()).ToArray());

        // For a build whose Build Snapshot was not imported, the fact that it could not be bundled is written to the snapshot state field (the state type of the Recording itself).
        var buildSnapshot = projectInfo.GetProperty("buildSnapshot");
        Assert.Equal(("notAvailable", "notBundled"), (buildSnapshot.GetProperty("source").GetString(), buildSnapshot.GetProperty("reason").GetString()));

        // run-info (a copy of the Run Summary meta) is placed directly under the run folder.
        using var runInfoFile = JsonDocument.Parse(
            store.Written[Path.Combine(recordingDirectory!, "runs", runDirectoryName, "run-info.json")]);
        Assert.Equal(RunId, runInfoFile.RootElement.GetProperty("runId").GetGuid());
        Assert.Equal(100, runInfoFile.RootElement.GetProperty("processId").GetInt32());
    }

    /// <summary>An imported build is bundled, and the index records the snapshot state as of the import (for a build without source, "missing" and the reason).</summary>
    [Fact]
    public async Task Freeze_ShouldWriteTheImportedSnapshotState_WhenSnapshotWasBundled()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = new DebuggerHostOptions { RtdRootPath = RtdRoot, FlightRecorderRingTicks = 8 };
        var repository = new ProcessRepository();
        new ObservedProcessBuilder().WithProcessId(100).WithRunId(RunId).WithStartTime(RunStartedAt)
            .WithProject(BuildMap(), flightRecorderRetention: ObservedProcessBuilder.DefaultFlightRecorderRetention).RegisterTo(repository);
        var project = repository.GetProjects(RunId).Single();
        RecordDiff(project, tickSeq: 11, 0);
        var store = new FakeRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        await buildSnapshotStore.ImportAsync(project.InstrumentationMap!, DeliveredSourceSnapshots.NotEmbedded, ct);
        var service = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            store,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            new ManualTimeProvider(BaseTime.AddMinutes(10)));

        var recordingDirectory = (await service.FreezeAsync(note: null, ct))?.RecordingDirectory;

        using var info = JsonDocument.Parse(store.Written[Path.Combine(recordingDirectory!, "recording-info.json")]);
        var projectInfo = Assert.Single(Assert.Single(info.RootElement.GetProperty("runs").EnumerateArray()).GetProperty("projects").EnumerateArray());
        // The fake build output has no source-snapshot (only the Map was imported).
        var buildSnapshot = projectInfo.GetProperty("buildSnapshot");
        Assert.Equal(("missing", "noSourceSnapshot"), (buildSnapshot.GetProperty("source").GetString(), buildSnapshot.GetProperty("reason").GetString()));
    }

    [Fact]
    public async Task Freeze_ShouldIncludeAllRuns_WhenProcessesShareProjectStableKey()
    {
        // When multiple runs with the same ProjectStableKey are active at once, they are not narrowed down by "1 project = 1 owner"; all runs are bundled.
        // Each run has an independent tick space, so tickRange has meaning only per run.
        var options = new DebuggerHostOptions { RtdRootPath = RtdRoot, FlightRecorderRingTicks = 8 };
        var retention = new FlightRecorderRetention(RingTicks: 8, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0);
        var secondRunId = Guid.Parse("bbbbbbbb-1111-2222-3333-444444444444");
        var secondStartTime = RunStartedAt.AddMinutes(1);
        var repository = new ProcessRepository();
        new ObservedProcessBuilder().WithProcessId(100).WithRunId(RunId).WithStartTime(RunStartedAt)
            .WithProject(BuildMap(), flightRecorderRetention: retention).RegisterTo(repository);
        new ObservedProcessBuilder().WithProcessId(200).WithRunId(secondRunId).WithStartTime(secondStartTime)
            .WithProject(BuildMap(), flightRecorderRetention: retention).RegisterTo(repository);
        RecordDiff(repository.GetProjects(RunId).Single(), tickSeq: 11, 0);
        RecordDiff(repository.GetProjects(secondRunId).Single(), tickSeq: 21, 1);
        var store = new FakeRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        var service = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            store,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            new ManualTimeProvider(BaseTime.AddMinutes(10)));

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        using var info = JsonDocument.Parse(store.Written[Path.Combine(recordingDirectory!, "recording-info.json")]);
        var runInfos = info.RootElement.GetProperty("runs").EnumerateArray().ToList();
        Assert.Equal(2, runInfos.Count);

        // Each run has timeline / trace-log / run-info in its own folder, and tickRange matches between the manifest and the actual files.
        foreach (var (runId, startTime, processId, expectedRange) in new[]
        {
            (RunId, RunStartedAt, 100, new ulong[] { 11, 11 }),
            (secondRunId, secondStartTime, 200, [21, 21]),
        })
        {
            var runDirectoryName = SessionFileLayout.BuildRunDirectoryName(startTime, runId);
            var runInfo = Assert.Single(runInfos, run => run.GetProperty("runId").GetGuid() == runId);
            Assert.Equal(runDirectoryName, runInfo.GetProperty("directory").GetString());
            Assert.Equal(processId, runInfo.GetProperty("processId").GetInt32());
            var projectInfo = Assert.Single(runInfo.GetProperty("projects").EnumerateArray());
            Assert.Equal(expectedRange, TickRangeOf(projectInfo));

            var projectDirectory = ProjectDirectoryOf(recordingDirectory!, runDirectoryName, ProjectStableKey, ProjectBuildId);
            var timelineMeta = JsonLines.Parse(store.Written[Path.Combine(projectDirectory, "execution-timeline.jsonl")])[0];
            var traceLogMeta = JsonLines.Parse(store.Written[Path.Combine(projectDirectory, "trace-log.jsonl")])[0];
            Assert.Equal(runId, timelineMeta.GetProperty("runId").GetGuid());
            Assert.Equal(expectedRange, TickRangeOf(timelineMeta));
            Assert.Equal(expectedRange, TickRangeOf(traceLogMeta));
            Assert.True(store.Written.ContainsKey(Path.Combine(recordingDirectory!, "runs", runDirectoryName, "run-info.json")));
        }
    }

    [Fact]
    public async Task Freeze_ShouldSkipRuns_WhenHistoryWasNotRecorded()
    {
        var (service, store, _) = CreateService();

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        // A run with no records is not bundled (run-info is not created either). The result is an empty Recording with only recording-info (the completion marker).
        Assert.NotNull(recordingDirectory);
        var write = Assert.Single(store.Written);
        Assert.Equal(Path.Combine(recordingDirectory!, "recording-info.json"), write.Key);
        using var info = JsonDocument.Parse(write.Value);
        Assert.Empty(info.RootElement.GetProperty("runs").EnumerateArray());
    }

    [Fact]
    public async Task Freeze_ShouldReturnNull_WhenObservationConfigurationRootPathIsNotSet()
    {
        var options = new DebuggerHostOptions { RtdRootPath = null };
        var repository = new ProcessRepository();
        var store = new FakeRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        var service = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            store,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            new ManualTimeProvider(BaseTime));

        Assert.Null(await service.FreezeAsync(note: null, TestContext.Current.CancellationToken));
        Assert.Empty(store.Written);
    }
}
