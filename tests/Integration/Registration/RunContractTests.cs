using System.Collections.Concurrent;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Processes;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Registration;

/// <summary>
/// E2E of the run id contract: verifies that a real debuggee reconnects automatically across a brief disconnect (debugger restart),
/// names the same run id again, and is accepted as the same run.
/// Manages 2 generations of the debugger lifecycle by itself, so DebuggerIntegrationTestBase is not used.
/// </summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class RunContractTests
{
    [Fact]
    public async Task DebuggerRestart_ShouldReceiveSameRunId_FromReconnectingDebuggee()
    {
        var ct = TestContext.Current.CancellationToken;
        DebuggeeProcessHandle? handle = null;

        try
        {
            Guid firstRunId;

            await using (var firstDebugger = new DebuggerTestFixture())
            {
                await firstDebugger.StartAsync(ct);
                handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();

                var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(
                    firstDebugger.Client, handle.ProcessId);
                firstRunId = observedProcess.RunId;
                Assert.NotEqual(Guid.Empty, firstRunId);
            }

            // Restart the debugger (the debuggee process stays alive = the same run continues)
            await using var secondDebugger = new DebuggerTestFixture();
            await secondDebugger.StartAsync(ct);

            // The debuggee registers again by automatic reconnection, and the run id stays the same value assigned at startup
            var reobservedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(
                secondDebugger.Client, handle.ProcessId,
                assertionContext: "Re-registration after debugger restart");
            Assert.Equal(firstRunId, reobservedProcess.RunId);

            // Registering again includes not only the process but also the projects (the premise for observation to work after the reconnection)
            await DebuggerAssertions.AssertProjectReceivedAsync(
                reobservedProcess, assertionContext: "Re-registration after debugger restart");

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
        }
        finally
        {
            if (handle != null)
            {
                await handle.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// A debuggee that ends normally sends an end notice after the last tick. The debugger treats a run that received the end notice as "ended with an end notice",
    /// and tells it apart from a run disconnected without an end notice (what comes after the last received tick is unknown).
    /// </summary>
    [Fact]
    public async Task GracefulExit_ShouldEndTheRunWithAnEndNotice()
    {
        var ct = TestContext.Current.CancellationToken;
        DebuggeeProcessHandle? handle = null;

        try
        {
            await using var debugger = new DebuggerTestFixture();
            var terminations = new ConcurrentQueue<ProcessTerminatedEventArgs>();
            debugger.Client.ProcessTerminated += terminations.Enqueue;
            await debugger.StartAsync(ct);
            handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(debugger.Client, handle.ProcessId);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);

            var termination = await TestWait.UntilAsync(
                () => terminations.FirstOrDefault(args => args.RunId == observedProcess.RunId),
                args => args is not null,
                "the run ended after the debuggee exited",
                ct);
            Assert.Equal(RunEndKind.Completed, termination!.End.Kind);
        }
        finally
        {
            if (handle != null)
            {
                await handle.DisposeAsync();
            }
        }
    }
}
