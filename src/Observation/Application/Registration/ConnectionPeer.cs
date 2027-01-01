namespace RealtimeDebugger.Observation.Application.Registration;

/// <summary>What the debugger itself found out about the peer of one debuggee connection: the process that holds it. Decides whether the process id a registration declares is that process.</summary>
/// <remarks>
/// The first registration on the connection decides, and a different id declared later on the same connection is never confirmed.
/// Otherwise a peer behind a relay could find the id of the relay process by declaring one id after another.
/// </remarks>
/// <param name="processId">Process that holds the peer side of the connection. null if it is not known (the peer is not on this PC, the connection comes from a browser page, the OS cannot be asked).</param>
internal sealed class ConnectionPeer(int? processId)
{
    // Protects: the one-time decision (_decided, _confirmed). Registrations of one connection arrive in order, but the decision must not depend on that.
    private readonly Lock _gate = new();
    private bool _decided;
    private int? _confirmed;

    /// <summary>A peer whose process is not known. Nothing it declares is confirmed.</summary>
    public static ConnectionPeer Unknown() => new(null);

    /// <summary>Returns <paramref name="declaredProcessId"/> if it is the process that holds this connection; otherwise null.</summary>
    public int? Confirm(int? declaredProcessId)
    {
        lock (_gate)
        {
            if (!_decided)
            {
                _decided = true;
                _confirmed = processId is { } holder && declaredProcessId == holder ? holder : null;
            }

            return _confirmed is { } confirmed && declaredProcessId == confirmed ? confirmed : null;
        }
    }
}
