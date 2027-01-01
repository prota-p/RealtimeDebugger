using System.Collections.Concurrent;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Tracks the aggregates of connected processes. Element = ObservedProcess. The key is the RunId.</summary>
/// <remarks>
/// Confines the mapping between WebSocket connection IDs and runs here, so that upper layers can deal only with the run → project hierarchy.
/// </remarks>
[DomainRole(DomainRole.Repository)]
internal sealed class ProcessRepository
{
    private readonly ConcurrentDictionary<Guid, ObservedProcess> _processesByRunId = new();
    private readonly ConcurrentDictionary<Guid, ObservedProcess> _processesByClientId = new();

    // Runs that were cut without a signal (they may reconnect). The key is the RunId. Not shown in the list of connected ones (GetAll).
    private readonly ConcurrentDictionary<Guid, (ObservedProcess Process, DateTimeOffset DisconnectedAt)> _disconnectedByRunId = new();

    public void Register(ObservedProcess observedProcess, Guid webSocketClientId)
    {
        _processesByRunId[observedProcess.RunId] = observedProcess;
        _processesByClientId[webSocketClientId] = observedProcess;
    }

    /// <summary>Finds the counterpart when the same run identifies itself again on a new connection (a run that is connected, or one that was disconnected and retained).</summary>
    public ObservedProcess? FindForReconnect(Guid runId)
    {
        if (_processesByRunId.TryGetValue(runId, out var connected))
        {
            return connected;
        }

        return _disconnectedByRunId.TryGetValue(runId, out var disconnected) ? disconnected.Process : null;
    }

    /// <summary>Moves an existing run to a new connection. The mapping of the old connection is removed when its disconnection is processed (<see cref="Unregister"/>).</summary>
    public void Rebind(ObservedProcess observedProcess, Guid webSocketClientId, int? confirmedProcessId)
    {
        _disconnectedByRunId.TryRemove(observedProcess.RunId, out _);
        observedProcess.Rebind(webSocketClientId, confirmedProcessId);
        _processesByRunId[observedProcess.RunId] = observedProcess;
        _processesByClientId[webSocketClientId] = observedProcess;
    }

    /// <summary>Retains a run that was cut without a signal, in preparation for a reconnection.</summary>
    public void Retain(ObservedProcess observedProcess, DateTimeOffset disconnectedAt)
        => _disconnectedByRunId[observedProcess.RunId] = (observedProcess, disconnectedAt);

    /// <summary>Releases retained runs that are past their time limit (returns the memory of the windows of both layers).</summary>
    public void ReleaseRetainedBefore(DateTimeOffset threshold)
    {
        foreach (var pair in _disconnectedByRunId)
        {
            if (pair.Value.DisconnectedAt < threshold)
            {
                _disconnectedByRunId.TryRemove(pair);
            }
        }
    }

    public ObservedProcess? Unregister(Guid webSocketClientId)
    {
        if (!_processesByClientId.TryRemove(webSocketClientId, out var observedProcess))
        {
            return null;
        }

        // If the same run has already been moved to a new connection (it identified itself again before the disconnection was processed), only remove the mapping of the old connection.
        if (observedProcess.WebSocketClientId != webSocketClientId)
        {
            return null;
        }

        // If the same run has already been re-registered on a new connection (reconnection after a brief disconnection), ownership of the ledger entry has moved to the new connection.
        // Remove with a TryRemove conditional on reference equality, so that detecting the disconnection of the old connection does not delete the new registration.
        if (!_processesByRunId.TryRemove(new KeyValuePair<Guid, ObservedProcess>(observedProcess.RunId, observedProcess)))
        {
            return null;
        }

        return observedProcess;
    }

    /// <summary>Looks up by run id a run that is connected, or one retained in preparation for a reconnection (to add marks later to the record of a run that has ended).</summary>
    public ObservedProcess? FindRunIncludingDisconnected(Guid runId)
        => FindForReconnect(runId);

    /// <summary>Looks up a process by run id. null for a run that has ended (disconnected), because it has been unregistered.</summary>
    public ObservedProcess? GetByRunId(Guid runId) => _processesByRunId.TryGetValue(runId, out var observedProcess) ? observedProcess : null;

    /// <summary>Looks up a process from a connection (WebSocket client). Used to resolve which process a received message belongs to.</summary>
    public ObservedProcess? GetByWebSocketClientId(Guid webSocketClientId) => _processesByClientId.TryGetValue(webSocketClientId, out var observedProcess) ? observedProcess : null;

    public IEnumerable<ObservedProcess> GetAll() => _processesByRunId.Values;

    public IEnumerable<ObservedProject> GetProjects(Guid runId) => GetByRunId(runId)?.Projects.Values ?? [];

    public ObservedProject? GetProject(Guid runId, Guid buildId) => GetByRunId(runId)?.GetProject(buildId);
}
