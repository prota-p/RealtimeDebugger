using System.Threading;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Public.ObservationTick;

/// <summary>Unified observation result of 1 process × 1 tick.</summary>
/// <remarks>
/// A live view that passes ExecutionActivity and trace events at the same tick boundary. This view and <see cref="ObservationTickProjectActivity"/> must not be taken outside the callback (validity is checked per element).
/// <see cref="TraceEventEntry"/>, <see cref="ObservationLossEntry"/> and lists of them are immutable, so their references may be taken out (so that 4,096 trace events / tick are not copied per reader).
/// </remarks>
public sealed class ObservationTickUpdate
{
    private readonly IReadOnlyList<ObservationTickProjectActivity> _projectActivities;
    private readonly IReadOnlyList<TraceEventEntry> _events;
    private readonly IReadOnlyList<ObservationLossEntry> _losses;
    private readonly IReadOnlyList<UnrecordedObservation> _unrecorded;
    private readonly ExecutionNodeTable _executionNodes;
    private readonly int? _processId;
    private readonly Guid _runId;
    private readonly DateTimeOffset _runStartedAt;
    private readonly ulong _tickSeq;
    private readonly DateTimeOffset _timestamp;
    private int _isActive;

    internal ObservationTickUpdate(
        int? processId,
        Guid runId,
        DateTimeOffset runStartedAt,
        ulong tickSeq,
        DateTimeOffset timestamp,
        IReadOnlyList<ObservationTickProjectActivity> projectActivities,
        IReadOnlyList<TraceEventEntry> events,
        IReadOnlyList<ObservationLossEntry> losses,
        IReadOnlyList<UnrecordedObservation> unrecorded,
        ExecutionNodeTable executionNodes)
    {
        _executionNodes = executionNodes;
        _processId = processId;
        _runId = runId;
        _runStartedAt = runStartedAt;
        _tickSeq = tickSeq;
        _timestamp = timestamp;
        _projectActivities = projectActivities;
        _events = events;
        _losses = losses;
        _unrecorded = unrecorded;
    }

    public int? ProcessId
    {
        get
        {
            EnsureActive();
            return _processId;
        }
    }

    /// <summary>Identifier of the run this tick belongs to (the namespace of TickSeq coincides with the run).</summary>
    public Guid RunId
    {
        get
        {
            EnsureActive();
            return _runId;
        }
    }

    /// <summary>Start time of the run = when the RTD runtime started (material for the run folder name. Part of the outline metadata of the run).</summary>
    public DateTimeOffset RunStartedAt
    {
        get
        {
            EnsureActive();
            return _runStartedAt;
        }
    }

    public ulong TickSeq
    {
        get
        {
            EnsureActive();
            return _tickSeq;
        }
    }

    public DateTimeOffset Timestamp
    {
        get
        {
            EnsureActive();
            return _timestamp;
        }
    }

    internal void Activate()
    {
        Volatile.Write(ref _isActive, 1);

        foreach (var projectActivity in _projectActivities)
        {
            projectActivity.Activate();
        }
    }

    internal void Deactivate()
    {
        foreach (var projectActivity in _projectActivities)
        {
            projectActivity.Deactivate();
        }

        Volatile.Write(ref _isActive, 0);
    }

    public IEnumerable<ObservationTickProjectActivity> EnumerateProjectActivities()
    {
        foreach (var projectActivity in _projectActivities)
        {
            EnsureActive();
            yield return projectActivity;
        }
    }

    /// <summary>Trace events of this tick (hits and the starts / ends of waits. In order of number. All projects). An immutable list whose reference may be held outside the callback.</summary>
    public IReadOnlyList<TraceEventEntry> Events
    {
        get
        {
            EnsureActive();
            return _events;
        }
    }

    /// <summary>
    /// Execution Node table of this run. Look up from the node numbers of <see cref="Events"/>, following the parents (nodes are not trace events of a tick, so there is no list of the nodes that arrived in this tick).
    /// A live table whose reference may be held outside the callback (when looked up later, old nodes may have been discarded).
    /// </summary>
    public ExecutionNodeTable ExecutionNodes
    {
        get
        {
            EnsureActive();
            return _executionNodes;
        }
    }

    /// <summary>Observation Loss carried in this tick (Source Loss the debuggee discarded before emit, and what the debugger's tick processing discarded). An immutable list whose reference may be held outside the callback.</summary>
    public IReadOnlyList<ObservationLossEntry> Losses
    {
        get
        {
            EnsureActive();
            return _losses;
        }
    }

    /// <summary>
    /// Marks of observations that could not be put in the records of this run (scope is the whole run. Permanent facts, in the order added). The list as of this tick, and the same reference in a tick without a change.
    /// An immutable list whose reference may be held outside the callback (a mark added at registration arrives in the next tick).
    /// </summary>
    public IReadOnlyList<UnrecordedObservation> Unrecorded
    {
        get
        {
            EnsureActive();
            return _unrecorded;
        }
    }

    private void EnsureActive()
    {
        if (Volatile.Read(ref _isActive) == 0)
        {
            throw new InvalidOperationException(
                "ObservationTickUpdate is only valid while DebuggerHost.ObservationTickReceived is being raised.");
        }
    }
}
