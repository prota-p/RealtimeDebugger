using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>Builds the Freeze service over a fake store with one run and one project, and records ticks into that project. Each call of <see cref="CreateService"/> makes new instances.</summary>
internal static class FlightRecorderFreezeHarness
{
    public const string RtdRoot = "C:/rtd-freeze-test-root";
    public const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    public static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-08-23T12:00:00+00:00");

    // The run identity, to fix the location read on the session side (runs/<start time_short runId>/…).
    public static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    public static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);

    // Folders are separated by identity (run × BuildId), so the build of the default project is fixed.
    public static readonly Guid ProjectBuildId = Guid.Parse("d4d4d4d4-0000-4000-8000-000000000001");

    /// <summary>file0(Order.cs): method0 = Place(stmt 0 line10, stmt 1 line12) / method1 = Cancel(stmt 2 line20).</summary>
    public static ProjectInstrumentationMap BuildMap() =>
        InstrumentationMapFactory.Map(
            buildId: ProjectBuildId,
            projectName: "TestProject",
            projectStableKey: ProjectStableKey,
            files:
            [
                InstrumentationMapFactory.File(
                    "App\\Order.cs",
                    [InstrumentationMapFactory.Method("Order.Place"), InstrumentationMapFactory.Method("Order.Cancel")]),
            ],
            statements:
            [
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 10),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 12),
                InstrumentationMapFactory.Statement(fileId: 0, methodId: 1, startLine: 20),
            ]);

    public static void RecordDiff(ObservedProject project, ulong tickSeq, params int[] statementIds)
        => project.RecordActivityDiff(BitsOf(statementIds), tickSeq, BaseTime.AddMilliseconds(tickSeq * 100.0));

    public static TraceHitEntry Hit(ObservedProject project, int statementId, string value)
        => new(project.BuildId, statementId, ThreadId: 7, BaseTime.AddMilliseconds(500), [new VariableNode("a", "System.Int32", value, VariableKind.Primitive, [])]);

    /// <summary>Records one tick of Layer 2 (trace events / Source Loss / the held list) with the same tick wall-clock time as Layer 1.</summary>
    public static void RecordTrace(
        ObservedProject project,
        ulong tickSeq,
        IReadOnlyList<TraceEventEntry>? events = null,
        IReadOnlyList<ObservationLossEntry>? sourceLosses = null,
        IReadOnlyDictionary<int, HeldStatement>? held = null)
        => project.RecordTraceTick(tickSeq, TickAt(tickSeq), events ?? [], sourceLosses ?? [], held);

    public static DateTimeOffset TickAt(ulong tickSeq) => BaseTime.AddMilliseconds(tickSeq * 100.0);

    public static (FlightRecorderFreezeService Service, FakeRecordingStore Store, ObservedProject Project) CreateService(
        int flightRecorderRingTicks = 8,
        long traceMemoryLimitBytes = 1 << 20,
        Action<ObservedProcess>? configureProcess = null)
    {
        var options = new DebuggerHostOptions
        {
            RtdRootPath = RtdRoot,
            FlightRecorderRingTicks = flightRecorderRingTicks,
        };
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithRunId(RunId)
            .WithStartTime(RunStartedAt)
            .WithProject(BuildMap(), flightRecorderRetention: new FlightRecorderRetention(flightRecorderRingTicks, MemoryLimitBytes: 1 << 20, traceMemoryLimitBytes, CheckpointIntervalTicks: 0))
            .RegisterTo(repository);
        var project = repository.GetProjects(RunId).Single();
        configureProcess?.Invoke(repository.GetByRunId(RunId)!);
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
        return (service, store, project);
    }

    /// <summary>The folder of the default run's project inside the Recording (runs/&lt;run&gt;/projects/&lt;key&gt;/&lt;BuildId&gt;).</summary>
    public static string RunProjectDirectory(string recordingDirectory) => ProjectDirectoryOf(
        recordingDirectory, SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId), ProjectStableKey, ProjectBuildId);

    public static string ProjectDirectoryOf(string recordingDirectory, string runDirectoryName, string keyDirectory, Guid buildId) => Path.Combine(
        [recordingDirectory, "runs", runDirectoryName, "projects", .. keyDirectory.Split('/'), buildId.ToString("D")]);

    private static int[] BitsOf(params int[] statementIds)
    {
        var words = new int[1];
        foreach (var statementId in statementIds)
        {
            words[0] |= 1 << statementId;
        }

        return words;
    }
}
