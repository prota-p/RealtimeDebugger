using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The span of a node. The ticks of the first and the last trace event under the node (including descendants) within the window.</summary>
public readonly record struct ExecutionNodeSpan(ulong FirstTickSeq, ulong LastTickSeq);

/// <summary>
/// The rule for whether the node or the hit of the Focus still exists in the read source (ui/overview.md「システム起因の関心遷移」). Pure functions.
/// "When it is evaluated and who rewrites the Focus" belongs to the invisible pane (<c>FocusNodePolicyPane</c>), and the resolution of a Focus Link (<see cref="FocusUrlPolicy"/>) checks with the same functions.
/// </summary>
internal static class FocusNodePolicy
{
    /// <summary>Whether the node or hit of the Focus is gone from the read source (whether it should be cleared). False if neither is selected.</summary>
    /// <param name="previous">The previous containers and answer. If passed, the window is not scanned while the node's last trace event is still in the window (the result is the same).</param>
    public static bool IsGone(IObservationRuns runs, FocusState focus, ExecutionNodeSpanCache? previous = null)
    {
        if (focus.ExecutionNodeId is null)
        {
            previous?.Forget();
        }

        if (focus.ExecutionNodeId is null && focus.HitSeq is null)
        {
            return false;
        }

        if (focus.RunId is not { } runId || runs.FindRun(runId) is not { } run)
        {
            return true;
        }

        if (focus.HitSeq is { } hitSeq)
        {
            return focus.BuildId is not { } buildId || focus.StatementId is not { } statementId || focus.TickSeq is not { } tickSeq
                || HitAt(runs, runId, buildId, tickSeq, hitSeq) is not { } hit || hit.StatementId != statementId;
        }

        if (focus.ExecutionNodeId is not { } nodeId)
        {
            return false;
        }

        return !(previous is not null && previous.StillHasLastEvent(runs, runId, nodeId)) && SpanOf(runs, run, nodeId, previous) is null;
    }

    /// <summary>The hit with number <paramref name="hitSeq"/> in that tick of that project. Null if the record is not in the window or there is no hit with that number.</summary>
    public static TraceHitEntry? HitAt(IObservationRuns runs, Guid runId, Guid buildId, ulong tickSeq, ulong hitSeq)
    {
        if (runs.CaptureTraceTickHistory(runId, buildId, tickSeq, tickSeq) is not { } history)
        {
            return null;
        }

        foreach (var record in history.Records)
        {
            if (record.TickSeq == tickSeq)
            {
                return record.FindEvent(hitSeq) as TraceHitEntry;
            }
        }

        return null;
    }

    /// <summary>Looks up one node in the node table. Null if not in the table.</summary>
    public static ExecutionNodeEntry? FindNode(IObservationRuns runs, Guid runId, long nodeId)
    {
        foreach (var entry in runs.CollectExecutionNodes(runId, [nodeId]))
        {
            if (entry.NodeId == nodeId)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>
    /// The code of a node (the place when the node is selected). The method for a method node, the head statement of the loop for an iteration node. Null if the node's project is not in the run or the entry statement is not in the Map.
    /// </summary>
    public static FocusPlace? CodeOf(RunState run, ExecutionNodeEntry node)
    {
        if (run.FindProject(node.BuildId) is not { } project)
        {
            return null;
        }

        var statements = project.InstrumentationMap.StatementMappings;
        if ((uint)node.EntryStatementId >= (uint)statements.Count)
        {
            return null;
        }

        var statement = statements[node.EntryStatementId];
        if (node.Iteration > 0)
        {
            return new FocusPlace(run.RunId, node.BuildId, statement.FileId, null, node.EntryStatementId);
        }

        return statement.MethodId < 0 ? null : new FocusPlace(run.RunId, node.BuildId, statement.FileId, statement.MethodId, null);
    }

    /// <summary>
    /// The span of a node. The first and last ticks of the hits and Wait Events in the window (all projects of the run) that are under node <paramref name="nodeId"/>. Null if there are none.
    /// </summary>
    /// <param name="previous">The previous containers. If passed, they are emptied and reused (the result is the same). The passed containers remember the location of the node's last trace event.</param>
    public static ExecutionNodeSpan? SpanOf(IObservationRuns runs, RunState run, long nodeId, ExecutionNodeSpanCache? previous = null)
    {
        var cache = previous ?? new ExecutionNodeSpanCache();
        cache.Forget();
        if (runs.TickRangeOf(run.RunId) is not { } window)
        {
            return null;
        }

        // The tree crosses projects, so look at the windows of all projects of the run.
        cache.Histories.Clear();
        cache.BuildIds.Clear();
        foreach (var project in run.Projects)
        {
            if (runs.CaptureTraceTickHistory(run.RunId, project.BuildId, window.From, window.To) is { } history)
            {
                cache.Histories.Add(history.Records);
                cache.BuildIds.Add(project.BuildId);
            }
        }

        var span = SpanOf(cache.Histories, nodeId, nodeIds => runs.CollectExecutionNodes(run.RunId, nodeIds), cache);
        if (span is { } found)
        {
            cache.Remember(runs, run.RunId, nodeId, cache.BuildIds[cache.LastHistoryIndex], found.LastTickSeq);
        }

        return span;
    }

    /// <param name="collectNodes">The entry point that returns the nodes up to the ancestors from the node numbers of trace events (<c>CollectExecutionNodes</c> of the Read Port).</param>
    internal static ExecutionNodeSpan? SpanOf(
        IReadOnlyList<IReadOnlyList<TraceTickRecord>> histories,
        long nodeId,
        Func<IEnumerable<long>, IReadOnlyList<ExecutionNodeEntry>> collectNodes,
        ExecutionNodeSpanCache? previous = null)
    {
        var cache = previous ?? new ExecutionNodeSpanCache();
        var eventNodeIds = cache.EventNodeIds;
        var parents = cache.Parents;
        var under = cache.Under;
        eventNodeIds.Clear();
        parents.Clear();
        under.Clear();

        // 1) Collect the node numbers that the trace events in the window point to. Read the sequences by index (foreach through an interface allocates an enumerator per record).
        for (var index = 0; index < histories.Count; index++)
        {
            var records = histories[index];
            for (var at = 0; at < records.Count; at++)
            {
                var record = records[at];
                var events = record.Events;
                for (var e = 0; e < events.Count; e++)
                {
                    eventNodeIds.Add(events[e].ExecutionNodeId);
                }
            }
        }

        eventNodeIds.Remove(0);
        if (eventNodeIds.Count == 0)
        {
            return null;
        }

        // 2) Look up the nodes up to the ancestors, and decide which numbers are under the node.
        foreach (var entry in collectNodes(eventNodeIds))
        {
            parents[entry.NodeId] = entry.ParentNodeId;
        }

        foreach (var id in eventNodeIds)
        {
            IsUnder(id);
        }

        // 3) The first and last ticks of the trace events under the node (also remembers the position of the record sequence with the last trace event).
        ulong first = 0, last = 0;
        for (var index = 0; index < histories.Count; index++)
        {
            var records = histories[index];
            for (var at = 0; at < records.Count; at++)
            {
                var record = records[at];
                if ((first != 0 && record.TickSeq >= first && record.TickSeq <= last) || !HasEventUnder(record))
                {
                    continue;
                }

                first = first == 0 ? record.TickSeq : Math.Min(first, record.TickSeq);
                if (record.TickSeq > last)
                {
                    last = record.TickSeq;
                    cache.LastHistoryIndex = index;
                }
            }
        }

        return first == 0 ? null : new ExecutionNodeSpan(first, last);

        bool IsUnder(long id)
        {
            if (under.TryGetValue(id, out var known))
            {
                return known;
            }

            // Follow the parents (the number of steps is capped at the number of nodes, so it stops even if the table is broken and forms a cycle).
            var result = false;
            var current = id;
            for (var steps = 0; steps <= parents.Count; steps++)
            {
                if (current == nodeId)
                {
                    result = true;
                    break;
                }

                if (under.TryGetValue(current, out var ancestor))
                {
                    result = ancestor;
                    break;
                }

                if (!parents.TryGetValue(current, out var parent) || parent == 0)
                {
                    break;
                }

                current = parent;
            }

            under[id] = result;
            return result;
        }

        bool HasEventUnder(TraceTickRecord record)
        {
            var events = record.Events;
            for (var e = 0; e < events.Count; e++)
            {
                if (events[e].ExecutionNodeId is var id and not 0 && under.GetValueOrDefault(id))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
