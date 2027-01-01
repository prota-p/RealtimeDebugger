namespace RealtimeDebugger.Observation.Config;

/// <summary>Operational timeout and retry constants of the Observation side. The basis for each value is recorded on its constant (coding-standards-concurrency.md「タイムアウトと容量の定数」).</summary>
internal static class ObservationTimeouts
{
    /// <summary>Per-session wait for the send/receive loops to end. Shorter than the broker's graceful default (5 seconds) so that the whole stop does not take too long even when all sessions are drained one after another.</summary>
    public static readonly TimeSpan SessionStopGraceful = TimeSpan.FromSeconds(2);

    /// <summary>Kestrel's ShutdownTimeout. A safeguard that is not reached as long as the active drain works; shortened because the default 30 seconds would detect a regression too late.</summary>
    public static readonly TimeSpan ServerShutdown = TimeSpan.FromSeconds(5);

    /// <summary>WebSocket keep-alive ping interval. Shorter than the ASP.NET Core default (2 minutes), so that liveness detection of idle connections is not left to the OS's TCP timeout.</summary>
    public static readonly TimeSpan WebSocketKeepAliveInterval = TimeSpan.FromSeconds(30);
}
