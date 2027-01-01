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

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Builds the writing side (Freeze) and the reading side of a Recording over one fake store, and records ticks into the project of its run. Each call of <see cref="CreateServices"/> makes new instances.</summary>
internal static class RecordingReadServiceHarness
{
    public const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    public static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-06T12:00:00+00:00");
    public static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    public static readonly DateTimeOffset RunStartedAt = BaseTime.AddSeconds(-30);

    private const string RtdRoot = "C:/rtd-recording-read-test-root";

    public static void RecordDiff(ObservedProject project, ulong tickSeq, params int[] statementIds)
        => project.RecordActivityDiff(BitsOf(statementIds), tickSeq, BaseTime.AddMilliseconds(tickSeq * 100.0));

    public static TraceHitEntry Hit(ObservedProject project, int statementId, string value)
        => new(project.BuildId, statementId, ThreadId: 7, BaseTime.AddMilliseconds(500), [new VariableNode("a", "System.Int32", value, VariableKind.Primitive, [])]);

    public static void RecordTrace(
        ObservedProject project,
        ulong tickSeq,
        IReadOnlyList<TraceEventEntry>? events = null,
        IReadOnlyList<ObservationLossEntry>? sourceLosses = null,
        IReadOnlyDictionary<int, HeldStatement>? held = null)
        => project.RecordTraceTick(tickSeq, TickAt(tickSeq), events ?? [], sourceLosses ?? [], held);

    public static DateTimeOffset TickAt(ulong tickSeq) => BaseTime.AddMilliseconds(tickSeq * 100.0);

    public static (FlightRecorderFreezeService FreezeService, RecordingReadService ReadService, FakeRecordingStore Store, ObservedProject Project) CreateServices(
        int flightRecorderRingTicks = 8,
        long traceMemoryLimitBytes = 1 << 20,
        int openedRecordingLimit = 4,
        Action<ObservedProcess>? configureProcess = null)
    {
        var options = new DebuggerHostOptions
        {
            RtdRootPath = RtdRoot,
            FlightRecorderRingTicks = flightRecorderRingTicks,
            OpenedRecordingLimit = openedRecordingLimit,
        };
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder()
            .WithProcessId(100)
            .WithRunId(RunId)
            .WithStartTime(RunStartedAt)
            .WithProject(BuildMap(), flightRecorderRetention: new FlightRecorderRetention(flightRecorderRingTicks, MemoryLimitBytes: 1 << 20, traceMemoryLimitBytes, CheckpointIntervalTicks: 0))
            .RegisterTo(repository);
        configureProcess?.Invoke(process);
        var project = repository.GetProjects(RunId).Single();
        var store = new FakeRecordingStore();
        var buildSnapshotStore = BuildSnapshotStoreFactory.Create(options);
        var freezeService = new FlightRecorderFreezeService(
            NullLogger<FlightRecorderFreezeService>.Instance,
            options,
            ObservationServiceFactory.CreateProcessRegistrationService(repository, buildSnapshotStore, options),
            store,
            buildSnapshotStore,
            ObservationServiceFactory.CreateScreenshotCaptureWorker(),
            ObservationServiceFactory.CreateScreenshotFreezeCopier(),
            new ManualTimeProvider(BaseTime.AddMinutes(10)));
        var readService = new RecordingReadService(NullLogger<RecordingReadService>.Instance, options, store, ObservationServiceFactory.CreateScreenshotStore());
        return (freezeService, readService, store, project);
    }

    /// <summary>Creates the state where a frozen Recording bundles the Map in builds/&lt;BuildId&gt;/ (the fake BuildSnapshotStore does not copy, so it is placed directly).</summary>
    public static void BundleMap(FakeRecordingStore store, string recordingDirectory, ProjectInstrumentationMap map)
        => store.Written[Path.Combine(
            recordingDirectory,
            "builds",
            SessionFileLayout.BuildBuildDirectoryName(map.BuildId),
            InstrumentationMapFile.Name)] = ProjectInstrumentationMapSerializer.Serialize(map);

    /// <summary>file0(Order.cs): method0 = Place(stmt 0 line10, stmt 1 line12) / method1 = Cancel(stmt 2 line20).</summary>
    private static ProjectInstrumentationMap BuildMap() =>
        InstrumentationMapFactory.Map(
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
