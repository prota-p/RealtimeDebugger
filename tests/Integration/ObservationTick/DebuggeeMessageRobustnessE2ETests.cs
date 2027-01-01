using System.Net.WebSockets;
using System.Text;
using Google.Protobuf;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Harness;

namespace RealtimeDebugger.Tests.Integration.ObservationTick;

/// <summary>
/// Even when a peer connected to the debuggee endpoint sends broken messages (unreadable binary, numbers or times out of range, a bit sequence longer than the Map),
/// the host and the observation of the other run continue. The test itself connects 2 debuggee roles (the breaking side and the legitimate side) to a real host.
/// </summary>
[Trait("Category", "Integration")]
public sealed class DebuggeeMessageRobustnessE2ETests : IDisposable
{
    private const int BrokenProcessId = 940001;
    private const int HealthyProcessId = 940002;

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-message-robustness-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Repository => Path.Combine(_root, "repo");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    public static TheoryData<string> BrokenTicks => new()
    {
        "statement-id-max",
        "statement-id-negative",
        "wait-statement-id-max",
        "build-id-wrong-length",
        "timestamp-out-of-range",
        "tick-seq-max",
        "unknown-build",
    };

    /// <summary>A tick with an out-of-range value stops at that tick (or that connection). The ticks of the other run keep being recorded.</summary>
    [Theory]
    [Trait("Threat", "debuggee-message-robustness")]
    [MemberData(nameof(BrokenTicks))]
    public async Task Host_ShouldKeepObservingTheOtherRun_WhenADebuggeeSendsABrokenTick(string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        var brokenBuildId = Guid.NewGuid();
        var healthyBuildId = Guid.NewGuid();
        await using var host = await StartHostAsync(ct);
        await using var broken = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await using var healthy = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(broken, host, BrokenProcessId, brokenBuildId, "src/Broken", ct);
        await RegisterAsync(healthy, host, HealthyProcessId, healthyBuildId, "src/Healthy", ct);

        await broken.EnqueueAsync(BrokenTick(kind, brokenBuildId), ct);

        // The ticks of the legitimate side are recorded even after the broken tick.
        await healthy.EnqueueAsync(Tick(tickSeq: 1, healthyBuildId), ct);
        await TestWait.UntilAsync(() => HasDiff(host, HealthyProcessId, healthyBuildId, 1), "healthy run tick 1 recorded", ct);
        await healthy.EnqueueAsync(Tick(tickSeq: 2, healthyBuildId), ct);
        await TestWait.UntilAsync(() => HasDiff(host, HealthyProcessId, healthyBuildId, 2), "healthy run tick 2 recorded", ct);
    }

    /// <summary>A tick number of an impossible size (more than 100 years' worth) is not accepted as a fact. The next tick of the run is recorded.</summary>
    [Theory]
    [Trait("Threat", "tick-range")]
    [InlineData(31_557_600_001UL)]
    [InlineData(ulong.MaxValue)]
    public async Task Host_ShouldDropTheTick_WhenTheTickNumberIsOutOfRange(ulong tickSeq)
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        await using var host = await StartHostAsync(ct);
        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(session, host, BrokenProcessId, buildId, "src/Broken", ct);

        await session.EnqueueAsync(Tick(tickSeq, buildId), ct);
        await session.EnqueueAsync(Tick(tickSeq: 2, buildId), ct);
        await TestWait.UntilAsync(() => HasDiff(host, BrokenProcessId, buildId, 2), "next tick recorded", ct);

        // Processing follows the order on the same connection, so when tick 2 is recorded, the previous tick has already been processed.
        Assert.Equal([2UL], ProjectOf(host, BrokenProcessId, buildId)!.CaptureFlightRecorderHistory().Diffs.Select(diff => diff.TickSeq));
    }

    /// <summary>A number exactly at the limit is accepted (positive control).</summary>
    [Fact]
    public async Task Host_ShouldRecordTheTick_WhenTheTickNumberIsAtTheLimit()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        await using var host = await StartHostAsync(ct);
        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(session, host, BrokenProcessId, buildId, "src/Broken", ct);

        await session.EnqueueAsync(Tick(31_557_600_000UL, buildId), ct);

        await TestWait.UntilAsync(() => HasDiff(host, BrokenProcessId, buildId, 31_557_600_000UL), "tick at the limit recorded", ct);
    }

    /// <summary>
    /// Even when a bit sequence longer than the Map (1 statement = 1 word) is sent, the Flight Recorder copies only up to the word count of the Map
    /// (copying at the received length would defeat the memory limit of the ring). The observation of the run also continues.
    /// </summary>
    [Fact]
    [Trait("Threat", "debuggee-message-robustness")]
    public async Task Host_ShouldTruncateExecutedBitsToTheMap_WhenADebuggeeSendsALongerSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        var buildId = Guid.NewGuid();
        await using var host = await StartHostAsync(ct);
        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(session, host, BrokenProcessId, buildId, "src/Broken", ct);

        // 1 million words (about 5 MB as packed varint; within the limit of 1 message).
        var oversized = new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId };
        oversized.ExecutedBits.AddRange(Enumerable.Repeat(-1, 1_000_000));
        await session.EnqueueAsync(
            new ObservationTickMessage
            {
                TickSeq = 1,
                TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ExecutionActivitySnapshots = { oversized },
            },
            ct);
        await TestWait.UntilAsync(() => HasDiff(host, BrokenProcessId, buildId, 1), "oversized tick recorded", ct);

        var diff = Assert.Single(ProjectOf(host, BrokenProcessId, buildId)!.CaptureFlightRecorderHistory().Diffs);
        Assert.Single(diff.ExecutedBitWords);
        Assert.Equal([0], StatementFlagBuffer.EnumerateSetBits(diff.ExecutedBitWords, 1));

        await session.EnqueueAsync(Tick(tickSeq: 2, buildId), ct);
        await TestWait.UntilAsync(() => HasDiff(host, BrokenProcessId, buildId, 2), "next tick recorded", ct);
    }

    /// <summary>A connection that sent binary unreadable as an Envelope is closed. The host and the observation of the other run continue.</summary>
    [Theory]
    [Trait("Threat", "debuggee-message-robustness")]
    [InlineData("garbage")]
    [InlineData("truncated")]
    [InlineData("text")]
    public async Task Host_ShouldKeepObservingTheOtherRun_WhenAConnectionSendsUnreadableBytes(string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        var healthyBuildId = Guid.NewGuid();
        await using var host = await StartHostAsync(ct);
        await using var healthy = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(healthy, host, HealthyProcessId, healthyBuildId, "src/Healthy", ct);

        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri(TestPorts.WebSocketUrl(TestPorts.DebuggeeMessageRobustness)), ct);
        var (bytes, type) = kind switch
        {
            // A tag with field number 0 (invalid as protobuf).
            "garbage" => (new byte[] { 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }, WebSocketMessageType.Binary),

            // Claims a length of 100 bytes, but has only 2 bytes of content.
            "truncated" => (new byte[] { 0x0A, 0x64, 0x01, 0x02 }, WebSocketMessageType.Binary),
            _ => (Encoding.UTF8.GetBytes("""{"type":"tick"}"""), WebSocketMessageType.Text),
        };
        await socket.SendAsync(bytes, type, endOfMessage: true, ct);

        await healthy.EnqueueAsync(Tick(tickSeq: 1, healthyBuildId), ct);
        await TestWait.UntilAsync(() => HasDiff(host, HealthyProcessId, healthyBuildId, 1), "healthy run tick 1 recorded", ct);

        // A new connection is also accepted (the endpoint is alive).
        await using var another = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await RegisterAsync(another, host, BrokenProcessId, Guid.NewGuid(), "src/Broken", ct);
    }

    private static ObservationTickMessage BrokenTick(string kind, Guid buildId)
    {
        var tick = Tick(tickSeq: 1, buildId);
        switch (kind)
        {
            case "statement-id-max":
                tick.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  BuildIdGuid = buildId, StatementId = int.MaxValue, ThreadId = 1 });
                break;
            case "statement-id-negative":
                tick.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  BuildIdGuid = buildId, StatementId = -1, ThreadId = 1 });
                break;
            case "wait-statement-id-max":
                tick.TraceEvents.Add(new TraceEvent { WaitStart = new WaitStartBody(), BuildIdGuid = buildId, StatementId = int.MaxValue, ThreadId = 1 });
                break;
            case "build-id-wrong-length":
                tick.ExecutionActivitySnapshots[0].BuildId = ByteString.CopyFrom(1, 2, 3);
                tick.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  BuildId = ByteString.CopyFrom(1, 2, 3), StatementId = 0, ThreadId = 1 });
                break;
            case "timestamp-out-of-range":
                tick.TimestampUnixMs = long.MaxValue;
                break;
            case "tick-seq-max":
                tick.TickSeq = ulong.MaxValue;
                tick.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  BuildIdGuid = buildId, StatementId = 0, ThreadId = 1 });
                break;
            case "unknown-build":
                tick.ExecutionActivitySnapshots[0].BuildIdGuid = Guid.NewGuid();
                tick.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  BuildIdGuid = Guid.NewGuid(), StatementId = 0, ThreadId = 1 });
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }

        return tick;
    }

    private static ObservationTickMessage Tick(ulong tickSeq, Guid buildId)
        => new()
        {
            TickSeq = tickSeq,
            TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ExecutionActivitySnapshots = { new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId, ExecutedBits = { 1 } } },
        };

    private async Task<DebuggerHost> StartHostAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Path.Combine(Repository, ".rtd", "config"));
        var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.DebuggeeMessageRobustness, RtdRootPath = Repository });
        await host.StartAsync(ct);
        return host;
    }

    /// <summary>Registers a process and a project (a Map with 1 statement), and waits until they are accepted.</summary>
    private async Task RegisterAsync(WebSocketMessageBroker session, DebuggerHost host, int processId, Guid buildId, string projectStableKey, CancellationToken ct)
    {
        var map = CreateMap(buildId, projectStableKey);
        await session.StartAsync(TestPorts.WebSocketUrl(TestPorts.DebuggeeMessageRobustness), ct);
        await session.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = processId,
                ProcessName = "MessageRobustnessTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = Guid.NewGuid(),
            },
            ct);
        await session.EnqueueAsync(ProjectRegistrationMessages.From(map), ct);
        await TestWait.UntilAsync(() => ProjectOf(host, processId, buildId) != null, "project registered", ct);
    }

    private static ObservedProject? ProjectOf(DebuggerHost host, int processId, Guid buildId)
        => host.GetProcesses().FirstOrDefault(process => process.ProcessId == processId)?.GetProject(buildId);

    private static bool HasDiff(DebuggerHost host, int processId, Guid buildId, ulong tickSeq)
        => ProjectOf(host, processId, buildId)?.CaptureFlightRecorderHistory().Diffs.Any(diff => diff.TickSeq == tickSeq) == true;

    private ProjectInstrumentationMap CreateMap(Guid buildId, string projectStableKey)
    {
        const string Source = "class Order { }";
        var projectDirectory = Path.Combine([Repository, .. projectStableKey.Split('/')]);
        Directory.CreateDirectory(Path.Combine(projectDirectory, "Checkout"));
        File.WriteAllText(Path.Combine(projectDirectory, "Checkout", "Order.cs"), Source);

        return InstrumentationMapFactory.Map(
            buildId: buildId,
            projectStableKey: projectStableKey,
            projectName: "App",
            projectAbsolutePath: projectDirectory,
            files:
            [
                InstrumentationMapFactory.File(
                    "Checkout\\Order.cs",
                    [InstrumentationMapFactory.Method("Order.Place")],
                    SourceContentHash.Compute(Encoding.UTF8.GetBytes(Source))),
            ],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0)]);
    }
}
