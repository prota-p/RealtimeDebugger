using System.Text.Json;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.FlightRecorder.FlightRecorderFreezeHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>
/// Freeze is not silent about what it did not put into the Recording or about state that continues from before the range. A project without a key also goes into the folder of its identity (BuildId), a project that was not included is listed in the index with the reason,
/// and a WaitPoint held since before the range is written to the state at the start in the meta of trace-log (so that the side that opens it does not restore it as "not held").
/// </summary>
public sealed class FlightRecorderFreezeWindowEdgeTests
{
    [Fact]
    public async Task Freeze_ShouldWriteTheHeldStateAtTheStart_WhenTheWaitBeganBeforeTheRange()
    {
        var (service, store, project) = CreateService(flightRecorderRingTicks: 2);
        RecordDiff(project, tickSeq: 10, 0);
        RecordTrace(project, tickSeq: 10, held: HeldLists.Of(HeldLists.Thread(statementId: 1, threadId: 7, TickAt(10), startSeq: 3, nodeId: 4)));
        RecordDiff(project, tickSeq: 11, 0);
        RecordDiff(project, tickSeq: 12, 0);

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        // The range is [11,12]. The stop at tick 10 is outside the range, but the thread is held throughout the range.
        var meta = JsonLines.Parse(store.Written[Path.Combine(RunProjectDirectory(recordingDirectory!), "trace-log.jsonl")])[0];
        var atStart = meta.GetProperty("atStart");
        // The held at the start has the same form as threads in a held line. A held thread has the node where it stopped and the start number (the start line is outside the range, so they exist only here)
        var held = Assert.Single(atStart.GetProperty("held").EnumerateArray());
        Assert.Equal(
            (1, 7, 4L, 3ul),
            (held.GetProperty("stmtId").GetInt32(), held.GetProperty("thread").GetInt32(), held.GetProperty("node").GetInt64(), held.GetProperty("startSeq").GetUInt64()));
        Assert.Equal(BaseTime.AddMilliseconds(1000), held.GetProperty("since").GetDateTimeOffset());
    }

    [Fact]
    public async Task Freeze_ShouldWriteTheLatestValuesAtTheStart_WhenTheirHitsWereBeforeTheRange()
    {
        var (service, store, project) = CreateService(flightRecorderRingTicks: 2);
        RecordDiff(project, tickSeq: 9, 0);
        RecordTrace(project, tickSeq: 9, events: [Hit(project, statementId: 0, "old")]);
        RecordDiff(project, tickSeq: 10, 0);
        RecordTrace(project, tickSeq: 10, events: [Hit(project, statementId: 0, "before")]);
        RecordDiff(project, tickSeq: 11, 1);
        RecordDiff(project, tickSeq: 12, 1);

        var recordingDirectory = (await service.FreezeAsync(note: null, TestContext.Current.CancellationToken))?.RecordingDirectory;

        // The range is [11,12]. Statement 0 was last executed before the range (tick 10). Its value is written to the state at the start, in the same form as a hit line.
        var meta = JsonLines.Parse(store.Written[Path.Combine(RunProjectDirectory(recordingDirectory!), "trace-log.jsonl")])[0];
        var latest = Assert.Single(meta.GetProperty("atStart").GetProperty("latest").EnumerateArray());
        Assert.Equal(0, latest.GetProperty("stmtId").GetInt32());
        Assert.Equal(10ul, latest.GetProperty("tick").GetUInt64());
        Assert.Equal("before", latest.GetProperty("locals")[0].GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Freeze_ShouldIncludeAnUnkeyedProject_UnderItsBuildDirectory()
    {
        // Adds a project without a key (outside `.rtd/`) to the same run. The folder is decided by the identity (BuildId), so it is included even without a key.
        var unkeyed = UnkeyedProject();
        var (service, store, project) = CreateService(configureProcess: process => process.AddProject(unkeyed));
        RecordDiff(project, tickSeq: 10, 0);
        RecordDiff(unkeyed, tickSeq: 10, 0);

        var result = await service.FreezeAsync(note: null, TestContext.Current.CancellationToken);

        var run = Assert.Single(result!.Summary.Runs);
        Assert.Empty(run.NotFrozen);
        var summary = Assert.Single(run.Projects, candidate => candidate.BuildId == UnkeyedBuildId);
        Assert.Equal(("Unkeyed", null), (summary.ProjectName, summary.ProjectStableKey));

        // The project in the index has its name and folder, and omits the Key (project) field. The meta of the contents does not have the Key field either.
        using var index = JsonDocument.Parse(store.Written[Path.Combine(result.RecordingDirectory, "recording-info.json")]);
        var written = Assert.Single(index.RootElement.GetProperty("runs")[0].GetProperty("projects").EnumerateArray(), candidate => candidate.GetProperty("buildId").GetGuid() == UnkeyedBuildId);
        Assert.False(written.TryGetProperty("project", out _));
        Assert.Equal($"projects/_unkeyed/{UnkeyedBuildId:D}", written.GetProperty("directory").GetString());
        var directory = ProjectDirectoryOf(result.RecordingDirectory, SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId), "_unkeyed", UnkeyedBuildId);
        var timelineMeta = JsonLines.Parse(store.Written[Path.Combine(directory, "execution-timeline.jsonl")])[0];
        Assert.False(timelineMeta.TryGetProperty("project", out _));
        Assert.Equal(UnkeyedBuildId, timelineMeta.GetProperty("buildId").GetGuid());
    }

    [Fact]
    public async Task Freeze_ShouldListProjectsItDidNotInclude_WithTheReason()
    {
        // Adds a project with an empty record to the same run (there is really nothing, so it is not a loss, but it is listed in the index with the reason).
        var (service, store, project) = CreateService(configureProcess: process => process.AddProject(UnkeyedProject()));
        RecordDiff(project, tickSeq: 10, 0);

        var result = await service.FreezeAsync(note: null, TestContext.Current.CancellationToken);

        var notFrozen = Assert.Single(Assert.Single(result!.Summary.Runs).NotFrozen);
        Assert.Equal((UnkeyedBuildId, "Unkeyed", global::RealtimeDebugger.Observation.Public.Recording.RecordingNotFrozenReason.Empty),
            (notFrozen.BuildId, notFrozen.ProjectName, notFrozen.Reason));
        using var index = JsonDocument.Parse(store.Written[Path.Combine(result.RecordingDirectory, "recording-info.json")]);
        var written = Assert.Single(index.RootElement.GetProperty("runs")[0].GetProperty("notFrozen").EnumerateArray());
        Assert.Equal("empty", written.GetProperty("reason").GetString());
    }

    private static readonly Guid UnkeyedBuildId = Guid.Parse("c3c3c3c3-0000-4000-8000-000000000001");

    private static ObservedProject UnkeyedProject()
    {
        var map = new ProjectInstrumentationMapBuilder().WithBuildId(UnkeyedBuildId).WithProjectStableKey(string.Empty)
            .AddFile("App\\Other.cs", ("Other.Run", 0)).AddStatement(fileId: 0, methodId: 0, startLine: 3).Build();
        return new(map.BuildId, "Unkeyed", projectRootPath: "", map, ObservedProcessBuilder.DefaultFlightRecorderRetention);
    }
}
