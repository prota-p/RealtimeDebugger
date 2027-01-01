using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Infrastructure.Recording;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Writes a Recording with the real Freeze into its own temporary folder, for the tests that modify the files and read them. Each test creates its own instance; disposing it deletes the folder.</summary>
internal sealed class RecordingRobustnessHarness : IDisposable
{
    public static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-06T12:00:00+00:00");
    public static readonly Guid RunId = Guid.Parse("aaaaaaaa-3333-4444-8555-666666666666");
    public static readonly Guid BuildId = Guid.Parse("b2b2b2b2-0000-4000-8000-00000000000b");
    private static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);
    public static readonly string RunDirectoryName = SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId);

    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    public string Root { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-recording-robustness-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public static string ProjectDirectory(string recordingDirectory)
        => Path.Combine([recordingDirectory, "runs", RunDirectoryName, "projects", .. ProjectStableKey.Split('/'), BuildId.ToString("D")]);

    public async Task<(RecordingReadService ReadService, string RecordingDirectory, NoticeStore Notices)> FreezeAsync(
        CancellationToken ct, IRecordingStore? readStore = null, DebuggerHostOptions? options = null, int statementCount = 2, int tickCount = 1)
    {
        options ??= new DebuggerHostOptions { RtdRootPath = Root, FlightRecorderRingTicks = 8 };
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithRunId(RunId)
            .WithStartTime(RunStartedAt)
            // The retention policy of the ring uses the same values as the launch options (the builder's defaults are 64 ticks, 1 MB).
            .WithProject(
                BuildMap(statementCount),
                new FlightRecorderRetention(
                    options.FlightRecorderRingTicks,
                    options.FlightRecorderMemoryLimitBytesPerProject,
                    options.FlightRecorderTraceMemoryLimitBytesPerProject,
                    CheckpointIntervalTicks: 0))
            .RegisterTo(repository);
        var project = repository.GetProjects(RunId).Single();
        for (var tick = 0; tick < tickCount; tick++)
        {
            project.RecordActivityDiff([0b11], (ulong)(11 + tick), BaseTime.AddMilliseconds(1_100 + (tick * 100)));
        }

        var recordingStore = new FileSystemRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        var freezeService = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            recordingStore,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            new ManualTimeProvider(BaseTime.AddMinutes(10)));
        var result = await freezeService.FreezeAsync(note: null, ct);
        Assert.NotNull(result);

        var notices = ObservationServiceFactory.CreateNoticeStore();
        var readService = new RecordingReadService(
            NullLogger<RecordingReadService>.Instance, options, readStore ?? recordingStore, ObservationServiceFactory.CreateScreenshotStore());
        return (readService, result.RecordingDirectory, notices);
    }

    private static ProjectInstrumentationMap BuildMap(int statementCount) =>
        InstrumentationMapFactory.Map(
            buildId: BuildId,
            projectStableKey: ProjectStableKey,
            projectName: "TestProject",
            files: [InstrumentationMapFactory.File("App\\Order.cs", [InstrumentationMapFactory.Method("Order.Place")])],
            statements: [.. Enumerable.Range(0, statementCount).Select(i => InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 10 + (i % 2 * 2)))]);
}
