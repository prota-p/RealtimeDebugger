using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Support;

/// <summary>A builder of the facts put into <c>ObservationRunStore</c> (the registration of 1 run and 1 project, and its Map).</summary>
internal static class ObservationRunStoreInputs
{
    public static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A Map with 1 file and 2 statements (ids 0 and 1).</summary>
    public static ProjectInstrumentationMap Map(Guid buildId) =>
        InstrumentationMapFactory.Map(
            buildId: buildId,
            files: [InstrumentationMapFactory.File("Program.cs")],
            statements: [InstrumentationMapFactory.Statement(fileId: 0), InstrumentationMapFactory.Statement(fileId: 0)]);

    public static RunRegistrationSnapshot Registration(
        int processId = 4242,
        Guid? runId = null,
        string entryAssemblyName = "App",
        string? buildSnapshotDirectory = null) =>
        new(
            runId ?? RunId,
            new RunSummary(
                processId,
                ProcessName: "App.exe",
                MachineName: "DEV-01",
                entryAssemblyName,
                UserLabel: string.Empty,
                StartedAt: DateTimeOffset.UnixEpoch),
            Projects:
            [
                new ProjectRegistrationSnapshot(
                    BuildId,
                    ProjectName: "App",
                    Source: new ProjectSourceSnapshot(@"C:\repo\src\App", buildSnapshotDirectory, []),
                    InstrumentationMap: Map(BuildId))
            ]);
}
