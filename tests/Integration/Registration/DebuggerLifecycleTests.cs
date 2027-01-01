using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Processes;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Registration;

/// <summary>Integration tests that pin the connection lifecycle (registration right after connect, drain at Stop).</summary>
/// <remarks>
/// No real debuggee process is started; the test itself plays the debuggee and directly operates the
/// <see cref="WebSocketMessageBroker"/> of Protocol. Each test uses a dedicated port, to allow parallel execution with the existing integration tests
/// (<see cref="TestPorts.DebuggerServer"/>).
/// </remarks>
[Trait("Category", "Integration")]
public class DebuggerLifecycleTests
{
    [Fact]
    public async Task ProcessRegistration_SentImmediatelyAfterConnect_ShouldNotBeLost()
    {
        const int port = TestPorts.LifecycleImmediateRegistration;
        const int processId = 910001;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = port });
        await host.StartAsync(TestContext.Current.CancellationToken);

        await using var debuggee = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await debuggee.StartAsync(TestPorts.WebSocketUrl(port), TestContext.Current.CancellationToken);
        // Send the registration message right after the connection is established, without a pause. Pins that the handler registration on the debugger side
        // is complete before the receive loop starts (the first message is not missed).
        await debuggee.EnqueueAsync(CreateRegistration(processId), TestContext.Current.CancellationToken);

        await TestWait.UntilAsync(
            () => host.GetProcesses().Any(process => process.ProcessId == processId),
            "ProcessRegistrationMessage sent immediately after connect received",
            TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task StopAsync_ShouldDrainRemainingSessions()
    {
        const int port = TestPorts.LifecycleDrain;
        const int processId = 910002;
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = port });
        var runId = Guid.NewGuid();
        var terminations = new List<ProcessTerminatedEventArgs>();
        host.ProcessTerminated += args =>
        {
            lock (terminations)
            {
                terminations.Add(args);
            }
        };
        await host.StartAsync(TestContext.Current.CancellationToken);

        await using var debuggee = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await debuggee.StartAsync(TestPorts.WebSocketUrl(port), TestContext.Current.CancellationToken);
        // Like a real debuggee, stop and return close when receiving ends by the close from the debugger (if it is not returned, the debugger's stop waits until the limit of the close handshake).
        var closeReply = debuggee.ReceiveCompletion.ContinueWith(_ => debuggee.StopAsync(), TaskScheduler.Default).Unwrap();
        await debuggee.EnqueueAsync(CreateRegistration(processId, runId), TestContext.Current.CancellationToken);
        await TestWait.UntilAsync(
            () => host.GetProcesses().Any(process => process.ProcessId == processId),
            "registration received before StopAsync",
            TestContext.Current.CancellationToken);

        var stopDuration = await MeasureAsync(() => host.StopAsync());
        await closeReply;

        // Regression pin of the stop time: the normal case (active drain) completes in under a second (about 45 ms measured locally; if the peer does not return close, the close handshake limit of 1 second is added). The threshold leaves
        // margin for CI fluctuation while staying below the server's ShutdownTimeout safeguard (5 seconds). This always detects a regression
        // to the timeout path (safeguard 5 seconds / default 30 seconds) caused by a missing drain (README of tests/Integration「Asserting on time」).
        var stopDurationLimit = TimeSpan.FromSeconds(3);
        Assert.True(
            stopDuration < stopDurationLimit,
            $"StopAsync took {stopDuration.TotalSeconds:F1}s (limit: {stopDurationLimit.TotalSeconds:F0}s). " +
            "Remaining sessions are likely no longer drained before server shutdown.");

        // After Stop completes, the remaining sessions are drained, the repository is empty, and ProcessTerminated has been raised.
        // The notification names the run from the registration (a pid is unique only within the machine and is also reused, so
        // RunId is the only clue by which the subscriber can identify the run).
        Assert.Empty(host.GetProcesses());
        lock (terminations)
        {
            var termination = Assert.Single(terminations);
            Assert.Equal(processId, termination.ProcessId);
            Assert.Equal(runId, termination.RunId);
        }
    }

    private static async Task<TimeSpan> MeasureAsync(Func<Task> action)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await action();
        return stopwatch.Elapsed;
    }

    private static ProcessRegistrationMessage CreateRegistration(int processId, Guid? runId = null) => new()
    {
        ProcessId = processId,
        ProcessName = "LifecycleTestProcess",
        RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        CommandLineArgs = string.Empty,
        MachineName = "TestMachine",
        RunIdGuid = runId ?? Guid.NewGuid()
    };
}
