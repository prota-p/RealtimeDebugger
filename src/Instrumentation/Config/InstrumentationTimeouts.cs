using System;

namespace RealtimeDebugger.Instrumentation.Config;

/// <summary>Operational timeout constants on the Instrumentation side. The basis for each value is recorded on its constant (coding-standards-concurrency.md「タイムアウトと容量の定数」).</summary>
internal static class InstrumentationTimeouts
{
    /// <summary>Limit on waiting for the dispatch loop to exit. Leaves enough margin for one flush cycle + completing the send, while keeping the exit of the host process finite.</summary>
    public static readonly TimeSpan DispatchLoopShutdown = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Limit on one attempt to connect to the debugger. A connection on the same PC takes less than 1 second, and it does not wait until the OS gives up on an unresponsive connection (about 21 seconds on Windows).
    /// An attempt that exceeds it is treated as a failure and retried in the next cycle.
    /// </summary>
    public static readonly TimeSpan ConnectAttempt = TimeSpan.FromSeconds(5);

    /// <summary>Cutoff for the final flush in the ProcessExit handler. Kept within the grace period the runtime gives ProcessExit (~2-3 seconds by default).</summary>
    public static readonly TimeSpan ProcessExitFlush = TimeSpan.FromSeconds(2);
}
