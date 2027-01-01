using ProtocolExecutionNode = RealtimeDebugger.Protocol.Messages.ExecutionNode;

using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>Table of the Execution Nodes of a run (number → node). Looked up from the node number of a trace event (hit, wait) by following the parents.</summary>
/// <remarks>
/// A node is not a trace event of a tick but a thing pointed to by number, so it is held in one table per run, not in the records of ticks (the parent may be a node of another project).
/// The debuggee resends, every period, the nodes in which trace events keep happening, so the age of a node is known from "the tick in which it last arrived".
/// Written by tick processing; read by the Control API, Freeze, and the trace-log writer (any thread).
/// </remarks>
[DomainRole(DomainRole.Entity)]
public sealed class ExecutionNodeTable
{
    // Protects: reads and writes of _nodes.
    private readonly Lock _gate = new();
    private readonly Dictionary<long, Slot> _nodes = [];

    // The period in which old nodes were last swept (tick ÷ period width). Written only by tick processing.
    private ulong _sweptPeriod = ulong.MaxValue;

    /// <summary>Creates a table from the nodes read from a Recording (a read-only table; it does not hold the ticks of arrival).</summary>
    internal static ExecutionNodeTable Restore(IEnumerable<ExecutionNodeEntry> nodes)
    {
        var table = new ExecutionNodeTable();
        foreach (var node in nodes)
        {
            table._nodes[node.NodeId] = new Slot(node, 0);
        }

        return table;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _nodes.Count;
            }
        }
    }

    /// <summary>Puts arrived nodes in the table (for a number that already exists, only advances "the tick in which it last arrived").</summary>
    /// <returns>The nodes discarded for exceeding <paramref name="capacity"/> (oldest last-arrival tick first). Empty if none were discarded.</returns>
    internal IReadOnlyList<ExecutionNodeEntry> Record(IReadOnlyList<ExecutionNodeEntry> nodes, ulong tickSeq, int capacity)
    {
        if (nodes.Count == 0)
        {
            return [];
        }

        lock (_gate)
        {
            foreach (var node in nodes)
            {
                _nodes[node.NodeId] = new Slot(node, tickSeq);
            }

            return _nodes.Count > capacity ? EvictOldestUnderLock(capacity) : [];
        }
    }

    /// <summary>true if the period has changed (time to sweep old nodes; returns true only once per period).</summary>
    internal bool IsSweepDue(ulong tickSeq)
    {
        var period = tickSeq / ProtocolExecutionNode.ResendIntervalTicks;
        if (period == _sweptPeriod)
        {
            return false;
        }

        _sweptPeriod = period;
        return true;
    }

    /// <summary>Treats the nodes of <paramref name="nodeIds"/>, together with their ancestors, as having "arrived in <paramref name="tickSeq"/>" (does nothing for numbers not in the table).</summary>
    /// <remarks>
    /// Called before sweeping, so that the nodes that held points to are not swept (observation-store.md「各モジュールが保持するデータと量」).
    /// </remarks>
    internal void Touch(IEnumerable<long> nodeIds, ulong tickSeq)
    {
        lock (_gate)
        {
            foreach (var nodeId in nodeIds)
            {
                var current = nodeId;
                // On reaching a node already advanced, its further ancestors have been advanced too
                while (current > 0 && _nodes.TryGetValue(current, out var slot) && slot.LastSeenTickSeq < tickSeq)
                {
                    _nodes[current] = slot with { LastSeenTickSeq = tickSeq };
                    current = slot.Node.ParentNodeId;
                }
            }
        }
    }

    /// <summary>Discards nodes no longer pointed to by the trace events (hits, waits) in the window or by held threads. <paramref name="oldestRetainedTickSeq"/> is the tick of the oldest Layer 2 record that any project of the run still holds.</summary>
    /// <remarks>
    /// The node of a trace event arrives at least once, together with its ancestors, within the period of that trace event. So a node that arrived only before "the tick of the oldest record − 1 period" is not reached from any remaining trace event.
    /// </remarks>
    internal int RemoveUnreachable(ulong oldestRetainedTickSeq)
    {
        if (oldestRetainedTickSeq <= ProtocolExecutionNode.ResendIntervalTicks)
        {
            return 0;
        }

        var tickSeq = oldestRetainedTickSeq - ProtocolExecutionNode.ResendIntervalTicks;
        lock (_gate)
        {
            List<long>? stale = null;
            foreach (var pair in _nodes)
            {
                if (pair.Value.LastSeenTickSeq < tickSeq)
                {
                    (stale ??= []).Add(pair.Key);
                }
            }

            if (stale == null)
            {
                return 0;
            }

            foreach (var nodeId in stale)
            {
                _nodes.Remove(nodeId);
            }

            return stale.Count;
        }
    }

    public bool TryGet(long nodeId, out ExecutionNodeEntry node)
    {
        lock (_gate)
        {
            if (_nodes.TryGetValue(nodeId, out var slot))
            {
                node = slot.Node;
                return true;
            }
        }

        node = default;
        return false;
    }

    /// <summary>
    /// Returns the nodes that can be reached by following the parents from <paramref name="nodeIds"/> (node numbers of trace events), in number order (parents first).
    /// </summary>
    /// <param name="alreadyKnown">Numbers of the nodes the reader already has (it has them together with their ancestors). On reaching one of these, stops following, and does not return that node.</param>
    /// <remarks>Numbers not in the table are not returned (the reader reads this as "the parent is unknown"). 0 (no node) is skipped.</remarks>
    public IReadOnlyList<ExecutionNodeEntry> CollectWithAncestors(IEnumerable<long> nodeIds, IReadOnlySet<long>? alreadyKnown = null)
    {
        var collected = new SortedDictionary<long, ExecutionNodeEntry>();
        lock (_gate)
        {
            foreach (var nodeId in nodeIds)
            {
                var current = nodeId;
                // On reaching a node already collected, its further ancestors have been collected too
                while (current > 0
                    && !collected.ContainsKey(current)
                    && alreadyKnown?.Contains(current) != true
                    && _nodes.TryGetValue(current, out var slot))
                {
                    collected.Add(current, slot.Node);
                    current = slot.Node.ParentNodeId;
                }
            }
        }

        return [.. collected.Values];
    }

    // The limit is a safeguard, so when it is exceeded, free 10% at once (do not discard one at a time every time)
    private List<ExecutionNodeEntry> EvictOldestUnderLock(int capacity)
    {
        var keep = Math.Max(capacity - (capacity / 10), 0);
        var evicted = _nodes.Values
            .OrderBy(slot => slot.LastSeenTickSeq)
            .ThenBy(slot => slot.Node.NodeId)
            .Take(_nodes.Count - keep)
            .Select(slot => slot.Node)
            .ToList();
        foreach (var node in evicted)
        {
            _nodes.Remove(node.NodeId);
        }

        return evicted;
    }

    private readonly record struct Slot(ExecutionNodeEntry Node, ulong LastSeenTickSeq);
}
