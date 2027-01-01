using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Tests.Harness;
using System.Text;
using System.Text.Json;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Integration.Recording;

/// <summary>
/// E2E of the Build Snapshot: makes 2 builds with a rebuild in between by the real Transformation, registers each as a run → Freeze.
/// Verifies that the Recording contains the snapshots + Maps of both builds, and that the source of that time can be read from the Recording alone even when the source on disk is rewritten.
/// The debuggee role is direct broker operation (the Transformation is real, and the files are real IO too).
/// </summary>
[Trait("Category", "Integration")]
public sealed class BuildSnapshotE2ETests : IDisposable
{
    /// <summary>Looks up the connected run from the OS pid of the debuggee that the test knows (Run Summary metadata). The identifier in the public API is the run id.</summary>
    private static ObservedProcess? ProcessOf(DebuggerHost host, int processId)
        => host.GetProcesses().FirstOrDefault(process => process.ProcessId == processId);

    private const int FirstProcessId = 920001;
    private const int SecondProcessId = 920002;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-build-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

    private string SourceDir => Path.Combine(_root, "src", "App");

    [Fact]
    public async Task FreezeAcrossRebuild_ShouldBundleBothBuildSnapshots_ReadableWithoutDisk()
    {
        var ct = TestContext.Current.CancellationToken;

        // Prepare the `.rtd/` marker (the base point of ProjectStableKey) and the configuration directory.
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));

        // Build A (v1 source) → edit the source → build B (v2 source). The real Transformation generates the snapshots + hashes.
        const string SourceV1 = "class App { static void Main() { System.Console.WriteLine(1); } }";
        const string SourceV2 = "class App { static void Main() { System.Console.WriteLine(2); } }";
        WriteSource(SourceV1);
        var firstBuild = RunTransformation();
        WriteSource(SourceV2);
        var secondBuild = RunTransformation();
        var firstMap = ExpandMap(firstBuild);
        var secondMap = ExpandMap(secondBuild);
        Assert.NotEqual(firstMap.BuildId, secondMap.BuildId);

        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.BuildSnapshot,
            RtdRootPath = _root,
        });
        await host.StartAsync(ct);

        // Register 2 runs with a rebuild in between (the run of build A and the run of build B), and accumulate history.
        await using var firstSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterRunAsync(firstSession, host, FirstProcessId, firstBuild, ct);
        await using var secondSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterRunAsync(secondSession, host, SecondProcessId, secondBuild, ct);

        // The run of build A has drift from the disk (v2), and the run of build B matches — the facts of drift detection are held.
        var firstDrift = ProcessOf(host, FirstProcessId)!.GetProject(firstMap.BuildId)!.SourceDrift;
        Assert.NotNull(firstDrift);
        var drift = Assert.Single(firstDrift.Drifts);
        Assert.Equal(SourceDriftKind.Modified, drift.Kind);
        Assert.Empty(ProcessOf(host, SecondProcessId)!.GetProject(secondMap.BuildId)!.SourceDrift!.Drifts);

        var recordingDirectory = (await host.FreezeAsync(note: "across rebuild", ct))?.RecordingDirectory;
        Assert.NotNull(recordingDirectory);

        // Even when the source on disk is destroyed after the Freeze, "the source of that time" can be read from the Recording alone.
        WriteSource("/* disk content destroyed after freeze */");

        AssertBundledBuildReadable(recordingDirectory!, firstMap.BuildId, SourceV1);
        AssertBundledBuildReadable(recordingDirectory!, secondMap.BuildId, SourceV2);

        // projects in recording-info points at builds/ by buildId.
        using var recordingInfo = JsonDocument.Parse(File.ReadAllText(Path.Combine(recordingDirectory!, "recording-info.json")));
        var bundledBuildIds = recordingInfo.RootElement.GetProperty("runs").EnumerateArray()
            .SelectMany(run => run.GetProperty("projects").EnumerateArray())
            .Select(project => project.GetProperty("buildId").GetGuid())
            .ToList();
        Assert.Contains(firstMap.BuildId, bundledBuildIds);
        Assert.Contains(secondMap.BuildId, bundledBuildIds);

        // The snapshot of an actual build has all its sources. That state is the same in 3 places: the project state, the snapshot state file and the table of contents.
        Assert.Equal(BuildSnapshotSource.Complete, ProcessOf(host, FirstProcessId)!.GetProject(firstMap.BuildId)!.BuildSnapshot!.Source);
        using var snapshotState = JsonDocument.Parse(File.ReadAllText(Path.Combine(recordingDirectory!, "builds", firstMap.BuildId.ToString("D"), "build-snapshot.json")));
        Assert.Equal("complete", snapshotState.RootElement.GetProperty("source").GetString());
        Assert.Empty(snapshotState.RootElement.GetProperty("missingFiles").EnumerateArray());
        Assert.All(
            recordingInfo.RootElement.GetProperty("runs").EnumerateArray().SelectMany(run => run.GetProperty("projects").EnumerateArray()),
            project => Assert.Equal("complete", project.GetProperty("buildSnapshot").GetProperty("source").GetString()));
    }

    /// <summary>Reads builds/&lt;buildId&gt;/ in the Recording alone, and checks that the snapshot matches the expected source and can be verified with the hash in the Map.</summary>
    private static void AssertBundledBuildReadable(string recordingDirectory, Guid buildId, string expectedSource)
    {
        var buildDirectory = Path.Combine(recordingDirectory, "builds", buildId.ToString("D"));
        var bundledMap = ProjectInstrumentationMapSerializer.Deserialize(
            File.ReadAllText(Path.Combine(buildDirectory, "ProjectInstrumentationMap.json")))!;
        Assert.Equal(buildId, bundledMap.BuildId);

        var fileMapping = Assert.Single(bundledMap.FileMappings);
        var snapshotBytes = File.ReadAllBytes(Path.Combine(
            buildDirectory, "source-snapshot", fileMapping.FileRelativePath.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Equal(expectedSource, RemoveBom(snapshotBytes));
        Assert.Equal(SourceContentHash.Compute(snapshotBytes), fileMapping.ContentSha256);
    }

    private static string RemoveBom(byte[] bytes)
        => new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true).ReadToEnd();

    private void WriteSource(string code)
    {
        Directory.CreateDirectory(SourceDir);
        File.WriteAllText(Path.Combine(SourceDir, "App.cs"), code);
    }

    /// <summary>
    /// For 1 build: compiles the source to DLL + PDB in obj with Roslyn, instruments it through the file version of the real Transformation's entry point,
    /// embeds the Map and the source in the DLL, and makes the registration message the debuggee sends (read before the next build overwrites the same DLL).
    /// </summary>
    private ProjectRegistrationMessage RunTransformation()
    {
        var request = IlEngineHarness.CompileProjectOnDisk(SourceDir, "App");
        var result = AssemblyInstrumentationFacade.InstrumentBuildOutput(request);
        Assert.Equal(BuildOutputInstrumentationOutcome.Instrumented, result.Outcome);
        return IlEngineHarness.RegistrationOf(request.AssemblyPath);
    }

    /// <summary>Registers 1 run with the broker, and sends 1 activity tick to accumulate Flight Recorder history.</summary>
    private static async Task RegisterRunAsync(
        WebSocketMessageBroker session,
        DebuggerHost host,
        int processId,
        ProjectRegistrationMessage build,
        CancellationToken ct)
    {
        var map = ExpandMap(build);
        await session.StartAsync(TestPorts.WebSocketUrl(TestPorts.BuildSnapshot), ct);
        await session.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = processId,
                ProcessName = "BuildSnapshotTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = Guid.NewGuid(),
            },
            ct);
        await session.EnqueueAsync(build, ct);
        await TestWait.UntilAsync(
            () => ProcessOf(host, processId)?.GetProject(map.BuildId) is not null,
            $"project registration with loaded map observed for process {processId}",
            ct);

        await session.EnqueueAsync(
            new ObservationTickMessage
            {
                TickSeq = 1,
                TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ExecutionActivitySnapshots = { new ProjectExecutionActivitySnapshot { BuildIdGuid = map.BuildId, ExecutedBits = { 1 } } },
            },
            ct);
        await TestWait.UntilAsync(
            () => ProcessOf(host, processId)?.GetProject(map.BuildId)?.CaptureFlightRecorderHistory().IsEmpty == false,
            $"Flight Recorder history accumulated for process {processId}",
            ct);
    }

    private static ProjectInstrumentationMap ExpandMap(ProjectRegistrationMessage build)
        => ProjectInstrumentationMapSerializer.DeserializeCompressed(new MemoryStream(build.InstrumentationMapBytes))!;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // A failure to clean up under temp must not affect the test result.
        }
    }
}
