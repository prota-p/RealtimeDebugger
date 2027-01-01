using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>Builds the registration service over the repository a test passes, and the registration messages of one run and its project.</summary>
internal static class ProcessRegistrationServiceHarness
{
    public const int ProcessId = 1234;
    public const string ProjectStableKey = "tests/debuggees/RegistrationProject";

    public static readonly Guid BuildId = Guid.Parse("0ffcc44a-94f5-4ffb-8715-37d0cd126f21");
    public static readonly Guid RunId = Guid.Parse("aaaaaaaa-1111-2222-3333-444444444444");
    public static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000002");

    public static ProcessRegistrationService CreateService(
        ProcessRepository repository,
        NoticeStore? notices = null,
        TimeProvider? timeProvider = null,
        ILogger<ProcessRegistrationService>? logger = null)
    {
        var options = new DebuggerHostOptions();
        return ObservationServiceFactory.CreateProcessRegistrationService(
            repository, BuildSnapshotStoreFactory.Create(options), options, notices, timeProvider: timeProvider, logger: logger);
    }

    /// <param name="peer">The peer of the connection. By default its process is unknown (nothing is confirmed).</param>
    public static ObservedProcess RegisterProcess(ProcessRegistrationService service, Guid? clientId = null, ConnectionPeer? peer = null)
    {
        return service.RegisterProcess(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "RegistrationTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = RunId,
            },
            clientId ?? ClientId,
            peer ?? ConnectionPeer.Unknown());
    }

    /// <summary>A registration message. The BuildId it states can be passed separately from the Map (to make the matching fail).</summary>
    public static ProjectRegistrationMessage CreateProjectRegistration(Guid buildId, ProjectInstrumentationMap map)
    {
        var registration = ProjectRegistrationMessages.From(map, projectName: "RegistrationProject");
        registration.BuildIdGuid = buildId;
        return registration;
    }

    /// <summary>The same form as a valid Map (its contents pass validation).</summary>
    public static ProjectInstrumentationMap MapOf(Guid buildId) => InstrumentationMapFactory.Map(
        buildId: buildId,
        projectName: "RegistrationProject",
        projectStableKey: ProjectStableKey,
        projectAbsolutePath: Path.GetTempPath(),
        files: [InstrumentationMapFactory.File("Program.cs", [InstrumentationMapFactory.Method("Program.Main")])],
        statements: [InstrumentationMapFactory.Statement()]);
}
