using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The previous containers and the previous answer for the span of a node (<see cref="FocusNodePolicy.SpanOf(IObservationRuns, RunState, long, ExecutionNodeSpanCache?)"/>).
/// The caller (pane) holds one and passes it every time. Removing it does not change the result (only slower). Used only from the renderer thread.
/// </summary>
internal sealed record ExecutionNodeSpanCache
{
    private (IObservationRuns Runs, Guid RunId, long NodeId, Guid BuildId, ulong TickSeq)? _lastEvent;

    /// <summary>The record sequences of the window (per project).</summary>
    internal List<IReadOnlyList<TraceTickRecord>> Histories { get; } = [];

    /// <summary>The projects, in the same order as <see cref="Histories"/>.</summary>
    internal List<Guid> BuildIds { get; } = [];

    /// <summary>The node numbers that the trace events in the window point to.</summary>
    internal HashSet<long> EventNodeIds { get; } = [];

    /// <summary>Node number → parent number.</summary>
    internal Dictionary<long, long> Parents { get; } = [];

    /// <summary>Node number → whether it is under the node being examined.</summary>
    internal Dictionary<long, bool> Under { get; } = [];

    /// <summary>The position within <see cref="Histories"/> of the record sequence that had the last trace event.</summary>
    internal int LastHistoryIndex { get; set; }

    /// <summary>Remembers the location of the node's last trace event.</summary>
    internal void Remember(IObservationRuns runs, Guid runId, long nodeId, Guid buildId, ulong tickSeq) =>
        _lastEvent = (runs, runId, nodeId, buildId, tickSeq);

    /// <summary>Discards the remembered location (also lets go of the reference to the read source).</summary>
    internal void Forget() => _lastEvent = null;

    /// <summary>
    /// Whether the record of the remembered last trace event is still in the window, for the same read source, run, and node. Records do not change, so if it exists, the trace event under the node exists too.
    /// </summary>
    internal bool StillHasLastEvent(IObservationRuns runs, Guid runId, long nodeId)
    {
        if (_lastEvent is not { } known || !ReferenceEquals(known.Runs, runs) || known.RunId != runId || known.NodeId != nodeId
            || runs.CaptureTraceTickHistory(runId, known.BuildId, known.TickSeq, known.TickSeq) is not { } history)
        {
            return false;
        }

        foreach (var record in history.Records)
        {
            if (record.TickSeq == known.TickSeq)
            {
                return true;
            }
        }

        return false;
    }
}
