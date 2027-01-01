using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Integration.Support;
using System.Collections.Concurrent;

namespace RealtimeDebugger.Tests.Integration.Registration;

// RunContractTests covers the reconnection and re-registration of a real debuggee. To verify the resume order on the debugger side deterministically,
// the test itself plays the debuggee here and reproduces the disconnect and re-registration with the broker.
[Trait("Category", "Integration")]
public sealed class SessionResumeTests
{
    private const int ProcessId = 910004;
    private const int SecondProcessId = 910005;
    private const string ProjectStableKey = "tests/debuggees/SessionResumeProject";
    private static readonly Guid BuildId = Guid.Parse("5f1f7c25-6f0f-4a9e-9a3c-3a2b6c8d9e01");

    [Fact]
    public async Task PreRegisteredObservationConfiguration_ShouldBeAppliedAutomatically_OnProjectRegistration()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.SessionResume });
        await host.StartAsync(ct);

        await host.PutObservationSetAsync(Default(Row(ProjectStableKey, 0).On(MinimalMap)), ct);

        await using var session = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var configurations = RecordObservationConfigurationMessages(session);
        await ConnectAndRegisterAsync(session, host, ProcessId, ct);

        await TestWait.UntilAsync(
            () => configurations.Count,
            count => count == 1,
            "pre-registered tracepoint configuration applied automatically on project registration",
            ct);
        AssertObservationConfigurationEnabledBits(configurations.Single(), expectedBits: [0b1]);
    }

    [Fact]
    public async Task ProcessReregistration_ShouldReapplyObservationConfiguration_Automatically()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.SessionResume });
        var callback = new RecordingObservationTickCallback();
        host.ObservationTickReceived += callback.OnObservationTick;
        await host.StartAsync(ct);

        // Reproduces a reconnect after a brief disconnect: the same execution registers again, so the run id is the same in both sessions (connection ≠ execution)
        var runId = Guid.NewGuid();

        await using (var firstSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec()))
        {
            var firstSessionObservationConfigurations = RecordObservationConfigurationMessages(firstSession);
            await ConnectAndRegisterAsync(firstSession, host, ProcessId, ct, runId);

            await host.PutObservationSetAsync(Default(Row(ProjectStableKey, 0).On(MinimalMap), Row(ProjectStableKey, 1).On(MinimalMap)), ct);
            await WaitForLatestEnabledBitsAsync(
                firstSessionObservationConfigurations,
                expectedBits: [0b11],
                "tracepoint configuration delivered to the first session",
                ct);

            await firstSession.EnqueueAsync(CreateTraceHitTick(tickSeq: 1), ct);
            await TestWait.UntilAsync(
                () => callback.TraceHits.Any(hit => hit.TickSeq == 1),
                "TraceHit from the first session reached the stream",
                ct);
        }

        await TestWait.UntilAsync(
            () => !host.GetProcesses().Any(process => process.ProcessId == ProcessId),
            "process terminated on the debugger after disconnect",
            ct);

        await using var secondSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var secondSessionObservationConfigurations = RecordObservationConfigurationMessages(secondSession);
        await ConnectAndRegisterAsync(secondSession, host, ProcessId, ct, runId);

        // Registering again with the same run id is accepted as the same run (it does not split into another run)
        Assert.Equal(runId, host.GetProcesses().Single(process => process.ProcessId == ProcessId).RunId);

        await TestWait.UntilAsync(
            () => secondSessionObservationConfigurations.Count,
            count => count == 1,
            "tracepoint configuration re-applied automatically after re-registration",
            ct);
        AssertObservationConfigurationEnabledBits(secondSessionObservationConfigurations.Single(), expectedBits: [0b11]);

        await secondSession.EnqueueAsync(CreateTraceHitTick(tickSeq: 2), ct);
        await TestWait.UntilAsync(
            () => callback.TraceHits.Any(hit => hit.TickSeq == 2),
            "TraceHit from the re-registered session reached the stream",
            ct);
    }

    /// <summary>
    /// When the same run reconnects after a brief disconnect, the records (the project and the windows of both layers) keep being used without being recreated. A resent tick is discarded as the second time,
    /// and a tick that did not arrive is found by "the number it tried to send before" and made a mark on the run. A disconnect without an end notice is "ended by disconnect", and with it, "ended with an end notice".
    /// </summary>
    [Fact]
    public async Task Reconnect_ShouldKeepRecords_DropResentTicks_AndTellHowTheRunEnded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.SessionResume });
        var callback = new RecordingObservationTickCallback();
        host.ObservationTickReceived += callback.OnObservationTick;
        var terminations = new ConcurrentQueue<RealtimeDebugger.Observation.Public.Processes.ProcessTerminatedEventArgs>();
        host.ProcessTerminated += terminations.Enqueue;
        await host.StartAsync(ct);
        var runId = Guid.NewGuid();

        await using (var firstSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec()))
        {
            await ConnectAndRegisterAsync(firstSession, host, ProcessId, ct, runId);
            await firstSession.EnqueueAsync(CreateTraceHitTick(tickSeq: 1), ct);
            await TestWait.UntilAsync(() => callback.TraceHits.Any(hit => hit.TickSeq == 1), "tick 1 reached the stream", ct);
        }

        var disconnected = await TestWait.UntilAsync(
            () => terminations.FirstOrDefault(),
            termination => termination is not null,
            "the run ended by disconnect without an end notice",
            ct);
        Assert.Equal(new RunEnd(RunEndKind.Disconnected, 1), disconnected!.End);
        // A disconnected run leaves the list of connected runs (it is only kept in case of a reconnection).
        Assert.Null(host.GetProcess(runId));

        await using var secondSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await ConnectAndRegisterAsync(secondSession, host, ProcessId, ct, runId);
        var process = host.GetProcess(runId)!;
        Assert.Null(process.End);

        // tick 1 is a resend (the second time). tick 2 was tried but did not arrive.
        await secondSession.EnqueueAsync(CreateTraceHitTick(tickSeq: 1), ct);
        var third = CreateTraceHitTick(tickSeq: 3);
        third.PreviousTickSeq = 2;
        await secondSession.EnqueueAsync(third, ct);
        await TestWait.UntilAsync(() => callback.TraceHits.Any(hit => hit.TickSeq == 3), "tick 3 reached the stream", ct);

        Assert.Single(callback.TraceHits, hit => hit.TickSeq == 1);
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.TicksNotReceived, null, null, 2UL), Assert.Single(process.Unrecorded));
        // The records were not recreated (tick 1 from before the disconnect remains in the window).
        Assert.Contains(process.Projects[BuildId].FlightRecorder.CaptureTraceTickHistory(1, 3).Records, record => record.TickSeq == 1);

        await secondSession.EnqueueAsync(new RunEndMessage { LastTickSeq = 3 }, ct);
        await secondSession.StopAsync(ct);

        var completed = await TestWait.UntilAsync(
            () => terminations.Skip(1).FirstOrDefault(),
            termination => termination is not null,
            "the run ended with an end notice",
            ct);
        Assert.Equal(new RunEnd(RunEndKind.Completed, 3), completed!.End);
    }

    [Fact]
    public async Task SameProjectInMultipleProcesses_ShouldReceiveSameObservationConfiguration()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.SessionResume });
        await host.StartAsync(ct);

        await using var firstSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var firstSessionObservationConfigurations = RecordObservationConfigurationMessages(firstSession);
        await ConnectAndRegisterAsync(firstSession, host, ProcessId, ct);

        await using var secondSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        var secondSessionObservationConfigurations = RecordObservationConfigurationMessages(secondSession);
        await ConnectAndRegisterAsync(secondSession, host, SecondProcessId, ct);

        await host.PutObservationSetAsync(Default(Row(ProjectStableKey, 1).On(MinimalMap)), ct);

        await WaitForLatestEnabledBitsAsync(
            firstSessionObservationConfigurations,
            expectedBits: [0b10],
            "tracepoint configuration broadcast to the first process running the project",
            ct);
        await WaitForLatestEnabledBitsAsync(
            secondSessionObservationConfigurations,
            expectedBits: [0b10],
            "tracepoint configuration broadcast to the second process running the project",
            ct);
    }

    /// <summary>
    /// When a configuration is submitted after the registration, waits until the last configuration received has the expected contents.
    /// </summary>
    /// <remarks>
    /// The number of messages is not fixed. There is a gap between when the project becomes visible as registered and when the automatic application on the registration side reads the registry; if the submission comes in that gap,
    /// both the distribution of the submission and the automatic application of the registration send the same contents (2 messages). If the submission is later, 1 message. Either way the last message has the submitted contents.
    /// </remarks>
    private static async Task WaitForLatestEnabledBitsAsync(
        ConcurrentQueue<ObservationConfigurationMessage> messages,
        int[] expectedBits,
        string description,
        CancellationToken ct)
    {
        var expected = string.Join(",", expectedBits);
        await TestWait.UntilAsync(
            () => messages.LastOrDefault() is { } latest
                ? string.Join(",", latest.ProjectSnapshots.SelectMany(snapshot => snapshot.EnabledTracepointBits))
                : "(none)",
            bits => bits == expected,
            description,
            ct);
        AssertObservationConfigurationEnabledBits(messages.Last(), expectedBits);
    }

    private static ConcurrentQueue<ObservationConfigurationMessage> RecordObservationConfigurationMessages(
        WebSocketMessageBroker debuggeeSession)
    {
        var messages = new ConcurrentQueue<ObservationConfigurationMessage>();
        debuggeeSession.RegisterAsyncHandler<ObservationConfigurationMessage>((message, _) =>
        {
            messages.Enqueue(message);
            return Task.CompletedTask;
        });
        return messages;
    }

    private static async Task ConnectAndRegisterAsync(
        WebSocketMessageBroker debuggeeSession,
        DebuggerHost host,
        int processId,
        CancellationToken ct,
        Guid? runId = null)
    {
        await debuggeeSession.StartAsync(TestPorts.WebSocketUrl(TestPorts.SessionResume), ct);
        await debuggeeSession.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = processId,
                ProcessName = "SessionResumeTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = runId ?? Guid.NewGuid()
            },
            ct);
        await debuggeeSession.EnqueueAsync(ProjectRegistrationMessages.From(MinimalMap), ct);
        await TestWait.UntilAsync(
            () => host.GetProcesses().FirstOrDefault(process => process.ProcessId == processId)?.Projects.Count ?? 0,
            count => count > 0,
            "process and project registration observed on the debugger",
            ct);
    }

    private static ObservationTickMessage CreateTraceHitTick(ulong tickSeq) => new()
    {
        TickSeq = tickSeq,
        TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        TraceEvents =
        {
            new TraceEvent
            {
                Hit = new TraceHitBody(),
                BuildIdGuid = BuildId,
                StatementId = 0,
                ThreadId = 1,
                // A legitimate debuggee always puts the real time in a hit (0 is discarded as a broken record without a time).
                TimestampUnixMicros = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000
            }
        }
    };

    private static void AssertObservationConfigurationEnabledBits(ObservationConfigurationMessage message, int[] expectedBits)
    {
        var snapshot = Assert.Single(message.ProjectSnapshots);
        Assert.Equal(BuildId, snapshot.BuildIdGuid);
        Assert.Equal(expectedBits, snapshot.EnabledTracepointBits);
    }

    private static ProjectInstrumentationMap MinimalMap => new()
    {
        BuildId = BuildId,
        ProjectName = "SessionResumeProject",
        ProjectStableKey = ProjectStableKey,
        ProjectAbsolutePath = Path.GetTempPath(),
        FileMappings =
        [
            InstrumentationMapFactory.File("SessionResume.cs", [InstrumentationMapFactory.Method("SessionResume.Run()", 0)])
        ],
        StatementMappings =
        [
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 1, endLine: 1),
            InstrumentationMapFactory.Statement(fileId: 0, methodId: 0, startLine: 2, endLine: 2)
        ],
        StaticTypes = [],
        LoopMappings = [],
        LoopUnanalyzedEntryStatementIds = []
    };
}
