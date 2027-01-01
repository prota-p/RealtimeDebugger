using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Harness;

namespace RealtimeDebugger.Tests.Integration.Registration;

/// <summary>
/// Runs the guards on the Map and source zip contents received at registration through a real host (debuggee endpoint, registration, snapshot import, session writer). The test plays the debuggee (direct broker operation).
/// Values that point outside are "outside the storage location" within the temporary folder (even if a guard fails, nothing outside that folder is written or read).
/// A UNC project folder gets an unreachable name, and "not read" is checked by the state.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RegistrationPathGuardE2ETests : IDisposable
{
    private const int ProcessId = 930001;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-registration-guard-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Repository => Path.Combine(_root, "repo");

    private string ProjectDirectory => Path.Combine(Repository, "src", "App");

    private string Outside => Path.Combine(_root, "outside");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>
    /// The ProjectStableKey of the Map is an absolute path outside `.rtd`. The registration is rejected and put in a Notice, and nothing is written outside the session even when a tick comes.
    /// </summary>
    [Fact]
    [Trait("Threat", "session-write-path")]
    [Trait("Threat", "registration-paths")]
    public async Task Registration_ShouldBeRejected_AndWriteNothingOutside_WhenProjectStableKeyIsAbsolute()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        var registration = Registration(buildId, map => map["ProjectStableKey"] = Outside.Replace('\\', '/'));
        bool registered;
        IReadOnlyList<Notice> notices;

        await using (var host = await StartHostAsync(ct))
        {
            await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
            await RegisterAsync(session, host, registration, ct);

            // If the registration were accepted, execution-activity and trace-log would be written by this tick.
            await session.EnqueueAsync(
                new ObservationTickMessage
                {
                    TickSeq = 1,
                    TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ExecutionActivitySnapshots = { new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId, ExecutedBits = { 1 } } },
                    TraceEvents = { new TraceEvent { Hit = new TraceHitBody(),  BuildIdGuid = buildId, StatementId = 0, ThreadId = 1, TimestampUnixMicros = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000 } },
                },
                ct);
            // If it is rejected, this tick is discarded as a build with no destination (there is no fact to wait for).
            await TestWait.UntilAsync(
                () => HasHistory(host, buildId) || host.GetNotices().Any(IsRejection),
                "tick recorded or registration rejected",
                ct);
            registered = ProcessOf(host)?.GetProject(buildId) != null;
            notices = host.GetNotices();
        }

        // That nothing was written outside is checked after the host is stopped (after the drain of the writers).
        Assert.Empty(Directory.Exists(Outside) ? Directory.EnumerateFileSystemEntries(Outside, "*", SearchOption.AllDirectories) : []);
        Assert.False(registered);
        Assert.Equal(buildId, Assert.Single(notices, IsRejection).BuildId);
    }

    /// <summary>The FileRelativePath of the Map is an absolute path outside the storage location. The registration is rejected (the outside file is not read by the drift check and not rendered in Code).</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task Registration_ShouldBeRejected_WhenFileRelativePathIsAbsolute()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        var outsideFile = Path.Combine(Outside, "secret.txt");
        Directory.CreateDirectory(Outside);
        File.WriteAllText(outsideFile, "secret");
        var registration = Registration(buildId, map => map["FileMappings"]![0]!["FileRelativePath"] = outsideFile);

        await using var host = await StartHostAsync(ct);
        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(session, host, registration, ct);

        AssertRejected(host, buildId);
    }

    /// <summary>A registration without the Map (the debuggee could not fit it in 1 message). The registration is rejected and put in a Notice.</summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task Registration_ShouldBeRejected_WhenMapIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        var registration = Registration(buildId, _ => { });
        registration.InstrumentationMapBytes = [];

        await using var host = await StartHostAsync(ct);
        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(session, host, registration, ct);

        AssertRejected(host, buildId);
    }

    /// <summary>
    /// The source zip has an entry not in the Map (a name that goes outside the storage location). The registration passes, but the snapshot is not accepted (Rejected), and nothing is written outside the storage location.
    /// </summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task SourceSnapshot_ShouldBeRejected_AndWriteNothingOutside_WhenArchiveHasEntryOutsideTheMap()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        var registration = Registration(
            buildId,
            _ => { },
            Zip(("Checkout/Order.cs", Source), ("../../../../outside/planted.txt", "planted")));
        BuildSnapshotState? snapshot;

        await using (var host = await StartHostAsync(ct))
        {
            await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
            await RegisterAsync(session, host, registration, ct);
            snapshot = ProcessOf(host)?.GetProject(buildId)?.BuildSnapshot;
        }

        Assert.Equal(BuildSnapshotMissingReason.Rejected, snapshot?.Reason);
        Assert.False(Directory.Exists(Outside));
        Assert.Empty(Directory.EnumerateFiles(_root, "planted.txt", SearchOption.AllDirectories));
    }

    /// <summary>
    /// The project folder of the Map is not a local absolute path on this PC (UNC). The registration passes, and the disk is not read:
    /// the drift is "unreadable" for all files, the current disk root for Code is empty, and the source is only the received snapshot.
    /// </summary>
    [Fact]
    [Trait("Threat", "registration-paths")]
    public async Task Registration_ShouldBeAccepted_WithoutReadingDisk_WhenProjectFolderIsNotLocal()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        var registration = Registration(
            buildId,
            map => map["ProjectAbsolutePath"] = @"\\rtd-test-unreachable\share\App",
            Zip(("Checkout/Order.cs", Source)));

        await using var host = await StartHostAsync(ct);
        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(session, host, registration, ct);

        var project = ProcessOf(host)?.GetProject(buildId);
        Assert.NotNull(project);
        Assert.Equal(string.Empty, project.ProjectRootPath);
        Assert.Equal(SourceDriftKind.Unreadable, Assert.Single(project.SourceDrift!.Drifts).Kind);
        Assert.Equal(BuildSnapshotSource.Complete, project.BuildSnapshot!.Source);
    }

    /// <summary>Positive control: a regular Map (with the `\` separators of a Windows build) and source are registered, and written under the session.</summary>
    [Fact]
    public async Task Registration_ShouldBeAccepted_AndWriteUnderSession_WhenMapIsRegular()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        var registration = Registration(buildId, _ => { }, Zip(("Checkout/Order.cs", Source)));

        await using (var host = await StartHostAsync(ct))
        {
            await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
            await RegisterAsync(session, host, registration, ct);
            Assert.Equal(BuildSnapshotSource.Complete, ProcessOf(host)?.GetProject(buildId)?.BuildSnapshot?.Source);
            Assert.NotNull(ProcessOf(host)?.GetProject(buildId));
            Assert.DoesNotContain(host.GetNotices(), IsRejection);

            await session.EnqueueAsync(
                new ObservationTickMessage
                {
                    TickSeq = 1,
                    TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ExecutionActivitySnapshots = { new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId, ExecutedBits = { 1 } } },
                },
                ct);
            await TestWait.UntilAsync(() => HasHistory(host, buildId), "tick recorded", ct);
        }

        var written = Directory.EnumerateFiles(Path.Combine(Repository, ".rtd", "session", "runs"), "execution-activity.jsonl", SearchOption.AllDirectories);
        Assert.Contains(written, path => path.Contains(Path.Combine("src", "App"), StringComparison.Ordinal));
    }

    private async Task<DebuggerHost> StartHostAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.Combine(Repository, ".rtd", "config"));
        var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.RegistrationPathGuard, RtdRootPath = Repository });
        await host.StartAsync(ct);
        return host;
    }

    /// <summary>Registers a process and a project, and waits until the result of the registration (acceptance, or a rejection Notice) appears.</summary>
    private async Task RegisterAsync(WebSocketMessageBroker session, DebuggerHost host, ProjectRegistrationMessage registration, CancellationToken ct)
    {
        var buildId = registration.BuildIdGuid;
        await session.StartAsync(TestPorts.WebSocketUrl(TestPorts.RegistrationPathGuard), ct);
        await session.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "RegistrationPathGuardTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = Guid.NewGuid(),
            },
            ct);
        await session.EnqueueAsync(registration, ct);
        await TestWait.UntilAsync(
            () => ProcessOf(host)?.GetProject(buildId) != null || host.GetNotices().Any(IsRejection),
            "project registration accepted or rejected",
            ct);
    }

    private static ObservedProcess? ProcessOf(DebuggerHost host)
        => host.GetProcesses().FirstOrDefault(process => process.ProcessId == ProcessId);

    private static bool HasHistory(DebuggerHost host, Guid buildId)
        => ProcessOf(host)?.GetProject(buildId)?.CaptureFlightRecorderHistory().IsEmpty == false;

    private static bool IsRejection(Notice notice) => notice.Kind == NoticeKind.RegistrationRejected;

    private static void AssertRejected(DebuggerHost host, Guid buildId)
    {
        Assert.Null(ProcessOf(host)?.GetProject(buildId));
        var notice = Assert.Single(host.GetNotices(), IsRejection);
        Assert.Equal(buildId, notice.BuildId);
    }

    private const string Source = "class Order { }";

    /// <summary>
    /// Breaks a regular Map (the form Transformation writes: FileRelativePath with Windows `\` separators, with hashes) with <paramref name="tamper"/>,
    /// and makes it a registration in the form the debuggee sends (gzip). The writer (serialization) cannot write an invalid key, so it is broken at the JSON stage.
    /// </summary>
    /// <param name="sourceSnapshot">The source zip to put in the registration (null for a build that did not embed the source).</param>
    private ProjectRegistrationMessage Registration(Guid buildId, Action<JsonNode> tamper, byte[]? sourceSnapshot = null)
    {
        Directory.CreateDirectory(Path.Combine(ProjectDirectory, "Checkout"));
        File.WriteAllText(Path.Combine(ProjectDirectory, "Checkout", "Order.cs"), Source);

        var map = InstrumentationMapFactory.Map(
            buildId: buildId,
            projectStableKey: "src/App",
            projectName: "App",
            projectAbsolutePath: ProjectDirectory,
            files:
            [
                InstrumentationMapFactory.File(
                    "Checkout\\Order.cs",
                    [InstrumentationMapFactory.Method("Order.Place")],
                    SourceContentHash.Compute(Encoding.UTF8.GetBytes(Source))),
            ],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0)]);
        var json = JsonNode.Parse(ProjectInstrumentationMapSerializer.Serialize(map))!;
        tamper(json);

        var registration = ProjectRegistrationMessages.From(map);
        registration.InstrumentationMapBytes = Gzip(json.ToJsonString());
        registration.SourceSnapshotBytes = sourceSnapshot;
        registration.SourceSnapshotStatus = sourceSnapshot is null ? SourceSnapshotStatus.NotEmbedded : SourceSnapshotStatus.Included;
        return registration;
    }

    private static byte[] Gzip(string json)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal))
        {
            gzip.Write(Encoding.UTF8.GetBytes(json));
        }

        return output.ToArray();
    }

    /// <summary>A zip that lists the entry names and contents as they are (whether or not they match the Map).</summary>
    private static byte[] Zip(params (string EntryName, string Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                using var stream = zip.CreateEntry(entryName).Open();
                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return output.ToArray();
    }
}
