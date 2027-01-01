using System.Net;

namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>Port for asking the OS which process holds the peer side of a TCP connection that both ends of are on this PC. The host (OS-dependent implementation) implements it and registers it in DI.</summary>
/// <remarks>
/// A `process` target of a `Screenshot` captures a window of a process id that the debuggee declares. The debugger chooses a window only for an id that the OS confirms
/// to be the process holding the connection (`screenshot-target` in threat-model.md). If not registered, no id is confirmed, and a `process` target captures nothing.
/// </remarks>
public interface IConnectionPeerProcessQuery
{
    /// <summary>Id of the process that holds the connection from <paramref name="peer"/> to <paramref name="local"/>. null if the OS has no such connection or cannot be asked.</summary>
    int? FindPeerProcessId(IPEndPoint peer, IPEndPoint local);
}
