namespace RealtimeDebugger.Hosts.App;

/// <summary>Operational timeouts of the App host. The basis of each value is recorded on its constant (coding-standards-concurrency.md「タイムアウトと容量の定数」).</summary>
internal static class DebuggerAppTimeouts
{
    /// <summary>
    /// Grace period for stopping the UI endpoint (<c>HostOptions.ShutdownTimeout</c>). A UI endpoint that has begun stopping rejects new requests (accepts no circuit reconnection),
    /// so this is insurance not reached normally. It is the time until requests that passed before the rejection are cut, and is short because only circuits last long on the UI endpoint.
    /// With the default 30 seconds, one reconnection that slipped through would extend a stop with a tab open by 30 seconds.
    /// </summary>
    public static readonly TimeSpan UiShutdown = TimeSpan.FromSeconds(2);
}
