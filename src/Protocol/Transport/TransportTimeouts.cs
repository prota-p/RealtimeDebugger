using System;

namespace RealtimeDebugger.Protocol.Transport;

/// <summary>Operational timeout constants of the Transport layer. The basis for each value is recorded on its constant (coding-standards-concurrency.md「タイムアウトと容量の定数」).</summary>
internal static class TransportTimeouts
{
    /// <summary>Upper limit for sending the close handshake. Normally completes in milliseconds; this is the cutoff that keeps an unresponsive peer from delaying the whole stop.</summary>
    public static readonly TimeSpan CloseHandshake = TimeSpan.FromSeconds(1);

    /// <summary>Upper limit for waiting until pending messages are fully sent before stopping. Allows time to send the last tick and the end signal within the debuggee's exit (the 2-second grace period of ProcessExit).</summary>
    public static readonly TimeSpan SendDrain = TimeSpan.FromSeconds(1);

    /// <summary>Graceful upper limit for waiting until the send and receive loops end on their own. Leaves enough margin for canceled socket I/O to complete, while keeping the stop finite when there is no response.</summary>
    public static readonly TimeSpan GracefulLoopShutdown = TimeSpan.FromSeconds(5);
}
