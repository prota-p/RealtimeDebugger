using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using System;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Composition;

/// <summary>The full set of assembled debuggee-side parts. Holds the entry point (<see cref="Orchestrator"/>) and the shutdown procedure.</summary>
internal sealed class DebuggeeRuntimeGraph(
    DebuggeeRuntimeOrchestrator orchestrator,
    ObservationDispatchLoop dispatchLoop,
    WebSocketObservationChannel channel,
    WaitPointGateController waitPointGateController) : IAsyncDisposable
{
    public DebuggeeRuntimeOrchestrator Orchestrator { get; } = orchestrator;

    /// <summary>Stop order: dispatch loop (sends the last tick and the end signal, and also closes the channel) → release of the WaitPoint waits → channel (for when the loop failed to close it).</summary>
    public async ValueTask DisposeAsync()
    {
        await dispatchLoop.DisposeAsync().ConfigureAwait(false);
        waitPointGateController.Dispose();
        await channel.DisposeAsync().ConfigureAwait(false);
    }
}
