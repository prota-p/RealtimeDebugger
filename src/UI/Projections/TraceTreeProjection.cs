using System.Runtime.InteropServices;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The kind of one line of the tree (does not make the content of the row, only holds what it points to).</summary>
internal enum TraceTreeLineKind : byte
{
    Node,
    Fold,
    Hit,
    Variable,
    Wait,
    Loss,
    SetSwitch,
}

/// <summary>One line of the tree. The meanings of A, B, and C are determined by the kind.</summary>
/// <param name="A">Node = the index of the node / folded sequence = the index of the parent node / trace event and value = the index of the trace event.</param>
/// <param name="B">Folded sequence = the first grouped position in the parent's child sequence / value = the position in the value tree of the hit.</param>
/// <param name="C">Folded sequence = the number of grouped nodes.</param>
internal readonly record struct TraceTreeLine(TraceTreeLineKind Kind, int Depth, int A, int B = 0, int C = 0);

internal enum TraceTreeEventKind : byte
{
    Hit,
    Wait,
    Loss,
    SetSwitch,
}

/// <summary>One trace event in the window (after filtering). The order is by tick, and within a tick by number across projects (<see cref="TraceLogTick.Items"/>).</summary>
/// <param name="EntryIndex">The index in the merged record sequence.</param>
/// <param name="ItemIndex">The position in the record (in the trace event sequence for hits and waits, in the loss sequence for losses).</param>
/// <param name="NodeIndex">The index of the node it belongs to. -1 if it does not belong to a node.</param>
internal readonly record struct TraceTreeEvent(int EntryIndex, TraceTreeEventKind Kind, int ItemIndex, int NodeIndex, ulong TickSeq);

/// <summary>One node of the tree (nodes with trace events in the window, and their ancestors).</summary>
/// <param name="ParentIndex">The index of the parent node. -1 for a root.</param>
/// <param name="IsOrphan">There is no record of the parent (shown as a root). Also true when there is no record of the node itself.</param>
/// <param name="IsMissing">There is no record of the node itself (only the node number of the trace event is known).</param>
/// <param name="EventCount">The number of trace events under the node (including descendants).</param>
/// <param name="FirstTickSeq">The tick of the first trace event in the window under the node.</param>
/// <param name="LatestTickSeqAtFocus">The tick of the last trace event under the node up to the tick of the Focus. 0 if there is none.</param>
/// <param name="FirstDirectHit">The trace event index of the first hit directly under it. -1 if there is none.</param>
/// <param name="Line">The line showing this node (if hidden in a closed node or a folded sequence, the line hiding it).</param>
internal readonly record struct TraceTreeNodeInfo(
    ExecutionNodeEntry Entry,
    int ParentIndex,
    bool IsOrphan,
    bool IsMissing,
    int EventCount,
    ulong FirstTickSeq,
    ulong LatestTickSeqAtFocus,
    int FirstDirectHit,
    int Line);

/// <summary>The identity of a row. Used to find the same row before and after a redraw (in the tree, rows in the middle also come and go).</summary>
/// <param name="NodeId">The node number for a node row and a folded sequence row (for a folded sequence, the first grouped node). 0 for a trace event row.</param>
/// <param name="Item">The trace event number for a hit and a wait, the position among the losses in the record for a loss.</param>
/// <param name="Offset">0 for the trace event row itself. For an expanded value row, the position in the value tree + 1.</param>
internal readonly record struct TraceTreeAnchor(long NodeId, Guid BuildId, ulong TickSeq, TraceTreeEventKind EventKind, ulong Item, int Offset);

/// <summary>
/// The index of the tree order. The trace events of the window are nested under their ancestor nodes, and the sequence of lines (kind, depth, what they point to) is already made.
/// The content of rows is made by <see cref="TraceTreeProjection.RowAt"/> only for visible rows.
/// </summary>
internal sealed record TraceTreeIndex
{
    internal TraceTreeIndex(
        TraceLogFilter filter,
        IReadOnlySet<TraceLogHitKey> expanded,
        ulong focusTickSeq,
        TraceLogHead head,
        IReadOnlyList<(TraceLogSource Source, TraceTickRecord Record)> entries,
        IReadOnlySet<long> closed,
        TraceTreeContainers containers,
        int? cursorRow)
    {
        Filter = filter;
        Expanded = expanded;
        FocusTickSeq = focusTickSeq;
        Head = head;
        Entries = entries;
        Closed = closed;
        Containers = containers;
        CursorRow = cursorRow;
    }

    public static readonly TraceTreeIndex Empty = new(
        TraceLogFilter.None, new HashSet<TraceLogHitKey>(), 0, TraceLogHead.None, [], new HashSet<long>(), new TraceTreeContainers(), null);

    public TraceLogFilter Filter { get; }

    public IReadOnlySet<TraceLogHitKey> Expanded { get; }

    /// <summary>The opened values in the value trees of opened hits. The set at the time the index was made.</summary>
    public IReadOnlySet<TraceLogValueKey> OpenedValues { get; init; } = TraceLogProjection.NoOpenedValues;

    /// <summary>The base for counting the Age and "after the tick of the Focus" (the newest tick for the latest, the tick itself when pinned).</summary>
    public ulong FocusTickSeq { get; }

    public TraceLogHead Head { get; }

    /// <summary>The number of all rows (including the notice rows at the head).</summary>
    public int RowCount => Head.RowCount + Lines.Count;

    /// <summary>The "now here" row (the row of the last hit or wait up to the tick of the Focus. If hidden, the row hiding it). The row number including the notice rows at the head. Null if there is none.</summary>
    public int? CursorRow { get; }

    internal IReadOnlyList<(TraceLogSource Source, TraceTickRecord Record)> Entries { get; }

    internal List<TraceTreeEvent> Events => Containers.Events;

    internal List<TraceTreeNodeInfo> Nodes => Containers.Nodes;

    /// <summary>The child sequence per node. 0 or more is a trace event index; negative is the bitwise complement of a node index.</summary>
    internal List<List<int>?> Children => Containers.Children;

    internal Dictionary<long, int> NodeIndexById => Containers.NodeIndexById;

    internal Dictionary<Guid, TraceLogSource> SourcesByBuild => Containers.SourcesByBuild;

    internal IReadOnlySet<long> Closed { get; }

    internal List<TraceTreeLine> Lines => Containers.Lines;

    /// <summary>Per trace event, the line showing it (if hidden, the line hiding it). May be longer than the number of trace events (because it is reused).</summary>
    internal int[] EventLines => Containers.EventLines;

    /// <summary>The containers of this index. <see cref="TraceTreeProjection.BuildIndex"/> empties and uses them when making the next index (after that, this index cannot be read).</summary>
    internal TraceTreeContainers Containers { get; }

    /// <summary>An index with the same order, differing only in the tick of the Focus (points to the same containers).</summary>
    internal TraceTreeIndex WithFocusTick(ulong focusTickSeq) => new(Filter, Expanded, focusTickSeq, Head, Entries, Closed, Containers, CursorRow);
}

/// <summary>Tells apart the contents of the window (per project). Records do not change once made, and the window adds at the end and evicts from the head, so if the count and both ends are the same, the contents are the same.</summary>
internal readonly record struct TraceTreeWindowKey(Guid RunId, RunProjectState Project, int Count, TraceTickRecord? First, TraceTickRecord? Last, bool IsHeadTruncated);

/// <summary>
/// The containers of the tree index (what the index reads, and the work areas used only while making it). Held by one index and handed over to the next
/// (so that containers of the same size are not rebuilt every tick).
/// </summary>
internal sealed record TraceTreeContainers
{
    public List<TraceTreeEvent> Events { get; } = [];

    public List<TraceTreeNodeInfo> Nodes { get; } = [];

    public List<List<int>?> Children { get; } = [];

    public Dictionary<long, int> NodeIndexById { get; } = [];

    public Dictionary<Guid, TraceLogSource> SourcesByBuild { get; } = [];

    public List<TraceTreeLine> Lines { get; } = [];

    public int[] EventLines { get; private set; } = [];

    public List<TraceTreeWindowKey> Window { get; } = [];

    // From here down, used only while making the index.
    public List<long> EventNodeIds { get; } = [];

    public HashSet<long> NodeIds { get; } = [];

    public List<TraceTreeProjection.NodeBuild> Builds { get; } = [];

    public List<int> Roots { get; } = [];

    public List<int> Loose { get; } = [];

    /// <summary>Switches of the current set whose place is not yet decided (trace event indexes).</summary>
    public List<int> Switches { get; } = [];

    public List<int> Top { get; } = [];

    public Stack<TraceTreeProjection.WalkTask> Tasks { get; } = new();

    public List<TraceTreeProjection.WalkTask> Pending { get; } = [];

    /// <summary>The sequence of trace events and losses of one tick (emptied and used per tick).</summary>
    public List<TraceLogItem> Items { get; } = [];

    private readonly List<List<int>> _childLists = [];
    private int _childListsUsed;

    /// <summary>Empties everything (the allocated capacity remains).</summary>
    public void Clear()
    {
        Events.Clear();
        Nodes.Clear();
        Children.Clear();
        NodeIndexById.Clear();
        SourcesByBuild.Clear();
        Lines.Clear();
        Window.Clear();
        EventNodeIds.Clear();
        NodeIds.Clear();
        Builds.Clear();
        Roots.Clear();
        Loose.Clear();
        Switches.Clear();
        Top.Clear();
        Tasks.Clear();
        Pending.Clear();
        Items.Clear();
        _childListsUsed = 0;
    }

    /// <summary>Rents one child sequence for a node (empties a previously used one and returns it).</summary>
    public List<int> RentChildList()
    {
        if (_childListsUsed == _childLists.Count)
        {
            _childLists.Add([]);
        }

        var list = _childLists[_childListsUsed++];
        list.Clear();
        return list;
    }

    /// <summary>Makes the trace event → line table usable for <paramref name="count"/> entries.</summary>
    public int[] RentEventLines(int count)
    {
        if (EventLines.Length < count)
        {
            EventLines = new int[count];
        }

        return EventLines;
    }
}

/// <summary>The window of the Flight Recorder + the table of Execution Nodes → the rows of the Trace Log tree. Pure functions.</summary>
internal static class TraceTreeProjection
{
    /// <summary>Folds when at least this many sibling nodes with the same entry statement continue.</summary>
    internal const int FoldThreshold = 5;

    /// <summary>The number of nodes kept at the head of a folded sequence (one is kept at the end).</summary>
    internal const int FoldHeadCount = 3;

    /// <summary>The limit on how old a row can be to get the Age mark (the same number of ticks as the heat).</summary>
    internal const int FreshTicks = 10;

    internal enum TaskKind : byte
    {
        Item,
        Hide,
        Fold,
    }

    // The tree can become deep (recursion in the debuggee), so descend with a stack of tasks, not with recursive calls.
    internal readonly record struct WalkTask(TaskKind Kind, int A, int B, int C, int Depth);

    internal struct NodeBuild
    {
        public ExecutionNodeEntry Entry;
        public int ParentIndex;
        public bool IsOrphan;
        public bool IsMissing;
        public int EventCount;
        public int FirstSeq;
        public ulong FirstTickSeq;
        public ulong LatestTickSeqAtFocus;
        public int FirstDirectHit;
        public int Line;
        public List<int>? Children;
    }

    /// <param name="closed">The closed nodes (node numbers).</param>
    /// <param name="openedFolds">The opened sequences.</param>
    /// <param name="focusTickSeq">The tick of the Focus (the newest tick for the latest).</param>
    /// <param name="collectNodes">The entry point that returns the nodes up to the ancestors from the node numbers of trace events (<c>CollectExecutionNodes</c> of the Read Port).</param>
    /// <param name="previous">
    /// The previous index. If the window, filter, and notices at the head are the same, it is returned without rebuilding. When rebuilding, its containers are emptied and used,
    /// so the passed index must not be read afterwards (use only the return value).
    /// </param>
    /// <param name="isViewUnchanged">The contents of <paramref name="expanded"/>, <paramref name="closed"/>, <paramref name="openedFolds"/>, and <paramref name="openedValues"/> have not been changed since the previous time.</param>
    /// <param name="openedValues">The opened values in the value trees of opened hits (if none, only the first level).</param>
    public static TraceTreeIndex BuildIndex(
        IReadOnlyList<TraceLogSource> sources,
        TraceLogFilter filter,
        IReadOnlySet<TraceLogHitKey> expanded,
        IReadOnlySet<long> closed,
        IReadOnlySet<TraceLogFoldKey> openedFolds,
        ulong focusTickSeq,
        Func<IEnumerable<long>, IReadOnlyList<ExecutionNodeEntry>> collectNodes,
        TraceLogHead head,
        TraceTreeIndex? previous = null,
        bool isViewUnchanged = false,
        IReadOnlySet<TraceLogValueKey>? openedValues = null)
    {
        // The empty index is shared, so do not reuse its containers.
        var reusable = previous is null || ReferenceEquals(previous, TraceTreeIndex.Empty) ? null : previous;
        if (reusable is not null && isViewUnchanged && Reuse(reusable, sources, filter, expanded, focusTickSeq, head) is { } same)
        {
            return same;
        }

        return Build(
            sources, filter, expanded, closed, openedFolds, focusTickSeq, collectNodes, head, reusable?.Containers ?? new TraceTreeContainers(), openedValues);
    }

    /// <summary>
    /// The index to show without rebuilding, if the window, the filter and the notices at the head are the same as when <paramref name="previous"/> was built; null if it must be rebuilt.
    /// The caller checks that the expanded hits, closed nodes, opened folds and opened values have not changed.
    /// </summary>
    /// <remarks>While any hit is expanded, always null (B414: the order of its values is decided by the record alone, so this may be avoidable).</remarks>
    public static TraceTreeIndex? Reuse(
        TraceTreeIndex previous,
        IReadOnlyList<TraceLogSource> sources,
        TraceLogFilter filter,
        IReadOnlySet<TraceLogHitKey> expanded,
        ulong focusTickSeq,
        TraceLogHead head)
    {
        if (ReferenceEquals(previous, TraceTreeIndex.Empty) || expanded.Count != 0 || previous.Filter != filter || previous.Head != head
            || !IsSameWindow(previous.Containers.Window, sources))
        {
            return null;
        }

        if (previous.FocusTickSeq == focusTickSeq)
        {
            return previous;
        }

        // If the tick of the Focus is at or after the last trace event both before and now, the basis of the nodes' Age and the "now here" row do not change.
        var lastEventTick = previous.Events.Count == 0 ? 0 : previous.Events[^1].TickSeq;
        return previous.FocusTickSeq >= lastEventTick && focusTickSeq >= lastEventTick ? previous.WithFocusTick(focusTickSeq) : null;
    }

    /// <summary>
    /// Builds the index into <paramref name="containers"/> (emptied first; an index that was reading them cannot be read afterwards).
    /// Reads only its arguments, so it may run off the renderer while an index with other containers is shown (the sets must then be copies that nobody changes).
    /// </summary>
    public static TraceTreeIndex Build(
        IReadOnlyList<TraceLogSource> sources,
        TraceLogFilter filter,
        IReadOnlySet<TraceLogHitKey> expanded,
        IReadOnlySet<long> closed,
        IReadOnlySet<TraceLogFoldKey> openedFolds,
        ulong focusTickSeq,
        Func<IEnumerable<long>, IReadOnlyList<ExecutionNodeEntry>> collectNodes,
        TraceLogHead head,
        TraceTreeContainers containers,
        IReadOnlySet<TraceLogValueKey>? openedValues = null)
    {
        openedValues ??= TraceLogProjection.NoOpenedValues;
        containers.Clear();
        var merged = TraceLogProjection.MergeParts(sources);
        var sourcesByBuild = containers.SourcesByBuild;
        foreach (var source in sources)
        {
            sourcesByBuild[source.Project.BuildId] = source;
            containers.Window.Add(WindowKeyOf(source));
        }

        // 1) The set of trace events to show (those that passed the filter. Losses are shown regardless of the filter).
        var events = containers.Events;
        var eventNodeIds = containers.EventNodeIds;
        var nodeIds = containers.NodeIds;
        var items = containers.Items;
        var parts = CollectionsMarshal.AsSpan(merged);
        for (var firstEntry = 0; firstEntry < parts.Length;)
        {
            // Group the records of the same tick (per project) and look at them in number order across projects.
            var tickSeq = parts[firstEntry].Record.TickSeq;
            var end = firstEntry + 1;
            while (end < parts.Length && parts[end].Record.TickSeq == tickSeq)
            {
                end++;
            }

            items.Clear();
            TraceLogTick.AppendOrder(parts[firstEntry..end], items);
            foreach (var item in items)
            {
                var entryIndex = firstEntry + item.Part;
                var (source, record) = parts[entryIndex];
                if (item.IsSetSwitch)
                {
                    events.Add(new TraceTreeEvent(entryIndex, TraceTreeEventKind.SetSwitch, 0, -1, tickSeq));
                    eventNodeIds.Add(0);
                    continue;
                }

                if (item.IsLoss)
                {
                    events.Add(new TraceTreeEvent(entryIndex, TraceTreeEventKind.Loss, item.Index, -1, tickSeq));
                    eventNodeIds.Add(0);
                    continue;
                }

                var traceEvent = record.Events[item.Index];
                if (TraceLogProjection.Matches(source, traceEvent.StatementId, filter))
                {
                    var kind = traceEvent is TraceHitEntry ? TraceTreeEventKind.Hit : TraceTreeEventKind.Wait;
                    events.Add(new TraceTreeEvent(entryIndex, kind, item.Index, -1, tickSeq));
                    eventNodeIds.Add(traceEvent.ExecutionNodeId);
                    nodeIds.Add(traceEvent.ExecutionNodeId);
                }
            }

            firstEntry = end;
        }

        nodeIds.Remove(0);

        // 2) Borrow the nodes up to the ancestors from the node table and connect trace events to nodes. Children are in the order of their "first trace event in the window" (look at trace events in order, and connect a node to its parent when it first gets a trace event).
        var entries = nodeIds.Count == 0 ? [] : collectNodes(nodeIds);
        var nodeIndexById = containers.NodeIndexById;
        var builds = containers.Builds;
        foreach (var entry in entries)
        {
            nodeIndexById[entry.NodeId] = builds.Count;
            builds.Add(new NodeBuild { Entry = entry, ParentIndex = -1, FirstSeq = -1, FirstDirectHit = -1, Line = -1 });
        }

        var roots = containers.Roots;
        var loose = containers.Loose;
        var switches = containers.Switches;
        var looseSwitches = false;
        for (var e = 0; e < events.Count; e++)
        {
            var nodeId = eventNodeIds[e];
            var current = events[e];
            if (current.Kind == TraceTreeEventKind.SetSwitch)
            {
                // A switch of the current set is shown at its position in time order in the tree too. Its place is decided by the next trace event, so hold it until then.
                switches.Add(e);
                continue;
            }

            if (nodeId == 0)
            {
                loose.Add(e);
                continue;
            }

            if (!nodeIndexById.TryGetValue(nodeId, out var nodeIndex))
            {
                // There is no record of the node itself. Set up a provisional root with only the number, and group the trace events with the same number under it.
                var (source, record) = merged[current.EntryIndex];
                var threadId = record.Events[current.ItemIndex].ThreadId;
                nodeIndex = builds.Count;
                nodeIndexById[nodeId] = nodeIndex;
                builds.Add(new NodeBuild
                {
                    Entry = new ExecutionNodeEntry(source.Project.BuildId, nodeId, 0, -1, threadId),
                    ParentIndex = -1,
                    IsOrphan = true,
                    IsMissing = true,
                    FirstSeq = -1,
                    FirstDirectHit = -1,
                    Line = -1,
                });
            }

            events[e] = current with { NodeIndex = nodeIndex };
            var span = CollectionsMarshal.AsSpan(builds);
            if (switches.Count > 0)
            {
                PlaceSwitches(span, nodeIndex);
            }

            ref var owner = ref span[nodeIndex];
            (owner.Children ??= containers.RentChildList()).Add(e);
            if (current.Kind == TraceTreeEventKind.Hit && owner.FirstDirectHit < 0)
            {
                owner.FirstDirectHit = e;
            }

            var walk = nodeIndex;
            while (walk >= 0)
            {
                ref var node = ref span[walk];
                node.EventCount++;
                if (current.TickSeq <= focusTickSeq)
                {
                    node.LatestTickSeqAtFocus = current.TickSeq;
                }

                if (node.FirstSeq < 0)
                {
                    node.FirstSeq = e;
                    node.FirstTickSeq = current.TickSeq;
                    if (node.IsMissing || node.Entry.ParentNodeId == 0)
                    {
                        roots.Add(walk);
                    }
                    else if (nodeIndexById.TryGetValue(node.Entry.ParentNodeId, out var parentIndex))
                    {
                        node.ParentIndex = parentIndex;
                        (span[parentIndex].Children ??= containers.RentChildList()).Add(~walk);
                    }
                    else
                    {
                        node.IsOrphan = true;
                        roots.Add(walk);
                    }
                }

                walk = node.ParentIndex;
            }
        }

        // A switch with no trace event after it appears at the end of the root level.
        if (switches.Count > 0 || looseSwitches)
        {
            loose.AddRange(switches);
            switches.Clear();
            loose.Sort();
        }

        // Places the switches right before the row of the next trace event (if nodes first appear with that trace event, the row of the topmost node), at the same depth.
        // If the row is at the root level, leaves them to the root order as trace events that do not belong to a node.
        void PlaceSwitches(Span<NodeBuild> span, int ownerIndex)
        {
            var container = ownerIndex;
            while (span[container].FirstSeq < 0)
            {
                ref var fresh = ref span[container];
                if (fresh.IsMissing || fresh.Entry.ParentNodeId == 0 || !nodeIndexById.TryGetValue(fresh.Entry.ParentNodeId, out var parentIndex))
                {
                    container = -1;
                    break;
                }

                container = parentIndex;
            }

            foreach (var switchEvent in switches)
            {
                if (container < 0)
                {
                    loose.Add(switchEvent);
                    looseSwitches = true;
                    continue;
                }

                events[switchEvent] = events[switchEvent] with { NodeIndex = container };
                (span[container].Children ??= containers.RentChildList()).Add(switchEvent);
            }

            switches.Clear();
        }

        // 3) Roots are in node number order. A trace event that does not belong to a node is placed after the last of the "roots whose first trace event in the window is before it".
        var buildSpan = CollectionsMarshal.AsSpan(builds);
        roots.Sort((a, b) => builds[a].Entry.NodeId.CompareTo(builds[b].Entry.NodeId));
        var top = OrderTop(roots, loose, buildSpan, containers.Top);

        // 4) Flatten into the sequence of lines.
        var lines = containers.Lines;
        lines.EnsureCapacity(events.Count + builds.Count);
        var eventLines = containers.RentEventLines(events.Count);
        var tasks = containers.Tasks;
        for (var i = top.Count - 1; i >= 0; i--)
        {
            tasks.Push(new WalkTask(TaskKind.Item, top[i], 0, 0, 0));
        }

        var pending = containers.Pending;
        while (tasks.TryPop(out var task))
        {
            switch (task.Kind)
            {
                case TaskKind.Item when task.A >= 0:
                    EmitEvent(task.A, task.Depth);
                    break;

                case TaskKind.Item:
                    EmitNode(~task.A, task.Depth, buildSpan);
                    break;

                case TaskKind.Hide:
                    HideNode(task.A, task.B, buildSpan);
                    break;

                case TaskKind.Fold:
                {
                    var line = lines.Count;
                    lines.Add(new TraceTreeLine(TraceTreeLineKind.Fold, task.Depth, task.A, task.B, task.C));
                    var siblings = buildSpan[task.A].Children!;
                    for (var k = 0; k < task.C; k++)
                    {
                        tasks.Push(new WalkTask(TaskKind.Hide, ~siblings[task.B + k], line, 0, 0));
                    }

                    break;
                }
            }
        }

        for (var i = 0; i < builds.Count; i++)
        {
            var build = buildSpan[i];
            containers.Nodes.Add(new TraceTreeNodeInfo(
                build.Entry, build.ParentIndex, build.IsOrphan, build.IsMissing, build.EventCount,
                build.FirstTickSeq, build.LatestTickSeqAtFocus, build.FirstDirectHit, build.Line));
            containers.Children.Add(build.Children);
        }

        int? cursorRow = null;
        for (var e = events.Count - 1; e >= 0; e--)
        {
            if (events[e].Kind is TraceTreeEventKind.Hit or TraceTreeEventKind.Wait && events[e].TickSeq <= focusTickSeq)
            {
                cursorRow = eventLines[e] + head.RowCount;
                break;
            }
        }

        return new TraceTreeIndex(filter, expanded, focusTickSeq, head, merged, closed, containers, cursorRow) { OpenedValues = openedValues };

        void EmitEvent(int eventIndex, int depth)
        {
            var current = events[eventIndex];
            var kind = current.Kind switch
            {
                TraceTreeEventKind.Hit => TraceTreeLineKind.Hit,
                TraceTreeEventKind.Wait => TraceTreeLineKind.Wait,
                TraceTreeEventKind.SetSwitch => TraceTreeLineKind.SetSwitch,
                _ => TraceTreeLineKind.Loss,
            };
            eventLines[eventIndex] = lines.Count;
            lines.Add(new TraceTreeLine(kind, depth, eventIndex));
            if (current.Kind != TraceTreeEventKind.Hit || expanded.Count == 0)
            {
                return;
            }

            var (source, record) = merged[current.EntryIndex];
            var hit = (TraceHitEntry)record.Events[current.ItemIndex];
            var hitKey = new TraceLogHitKey(source.Project.BuildId, record.TickSeq, hit.Seq);
            if (expanded.Contains(hitKey))
            {
                var count = TraceLogProjection.ValueRowCount(hit, hitKey, openedValues);
                for (var offset = 0; offset < count; offset++)
                {
                    lines.Add(new TraceTreeLine(TraceTreeLineKind.Variable, depth + 1, eventIndex, offset));
                }
            }
        }

        void EmitNode(int nodeIndex, int depth, Span<NodeBuild> span)
        {
            ref var node = ref span[nodeIndex];
            var line = lines.Count;
            node.Line = line;
            lines.Add(new TraceTreeLine(TraceTreeLineKind.Node, depth, nodeIndex));
            if (closed.Contains(node.Entry.NodeId))
            {
                tasks.Push(new WalkTask(TaskKind.Hide, nodeIndex, line, 0, 0));
                return;
            }

            var siblings = node.Children;
            if (siblings is null)
            {
                return;
            }

            // Where nodes with the same entry statement continue, keep the first 3 and the last 1 and group those in between into one row.
            pending.Clear();
            var i = 0;
            while (i < siblings.Count)
            {
                if (siblings[i] >= 0)
                {
                    pending.Add(new WalkTask(TaskKind.Item, siblings[i], 0, 0, depth + 1));
                    i++;
                    continue;
                }

                var first = span[~siblings[i]].Entry;
                var end = i + 1;
                while (end < siblings.Count && siblings[end] < 0 && IsSameEntry(first, span[~siblings[end]].Entry))
                {
                    end++;
                }

                var folds = end - i >= FoldThreshold && !openedFolds.Contains(new TraceLogFoldKey(node.Entry.NodeId, first.BuildId, first.EntryStatementId));
                for (var k = i; k < end; k++)
                {
                    if (folds && k == i + FoldHeadCount)
                    {
                        pending.Add(new WalkTask(TaskKind.Fold, nodeIndex, k, end - 1 - k, depth + 1));
                        k = end - 2;
                        continue;
                    }

                    pending.Add(new WalkTask(TaskKind.Item, siblings[k], 0, 0, depth + 1));
                }

                i = end;
            }

            for (var k = pending.Count - 1; k >= 0; k--)
            {
                tasks.Push(pending[k]);
            }
        }

        void HideNode(int nodeIndex, int line, Span<NodeBuild> span)
        {
            ref var node = ref span[nodeIndex];
            node.Line = line;
            if (node.Children is null)
            {
                return;
            }

            foreach (var child in node.Children)
            {
                if (child >= 0)
                {
                    eventLines[child] = line;
                }
                else
                {
                    tasks.Push(new WalkTask(TaskKind.Hide, ~child, line, 0, 0));
                }
            }
        }
    }

    /// <summary>Makes the i-th row. Called only for visible rows. Out of range, falls back to a notice row at the head (never throws).</summary>
    public static TraceLogRow RowAt(TraceTreeIndex index, int row)
    {
        var built = BuildRow(index, row);
        return row == index.CursorRow ? built with { IsCursor = true } : built;
    }

    private static TraceLogRow BuildRow(TraceTreeIndex index, int row)
    {
        var headRows = index.Head.RowCount;
        if (row < headRows || row - headRows >= index.Lines.Count)
        {
            return index.Head.RowAt(row);
        }

        var line = index.Lines[row - headRows];
        switch (line.Kind)
        {
            case TraceTreeLineKind.Node:
                return NodeRow(index, line);

            case TraceTreeLineKind.Fold:
            {
                var parent = index.Nodes[line.A];
                var siblings = index.Children[line.A]!;
                var first = index.Nodes[~siblings[line.B]].Entry;
                var last = index.Nodes[~siblings[line.B + line.C - 1]].Entry;
                var isIteration = first.Iteration > 0;
                return new TraceLogRow(TraceLogRowKind.Fold, 0, default, null, null, null, null, null)
                {
                    Depth = line.Depth,
                    Fold = new TraceLogFold(
                        new TraceLogFoldKey(parent.Entry.NodeId, first.BuildId, first.EntryStatementId), line.C,
                        isIteration ? first.Iteration : first.NodeId, isIteration ? last.Iteration : last.NodeId, isIteration),
                };
            }
        }

        var current = index.Events[line.A];
        var (source, record) = index.Entries[current.EntryIndex];
        var inNode = current.NodeIndex >= 0;
        var isAfterFocus = current.TickSeq > index.FocusTickSeq;
        var fresh = FreshOf(current.TickSeq, index.FocusTickSeq);
        var placeForm = inNode ? TraceLogPlaceForm.Line : TraceLogPlaceForm.Full;
        switch (line.Kind)
        {
            case TraceTreeLineKind.Hit:
            {
                var hit = (TraceHitEntry)record.Events[current.ItemIndex];
                var key = new TraceLogHitKey(source.Project.BuildId, record.TickSeq, hit.Seq);
                return new TraceLogRow(
                    TraceLogRowKind.Hit, record.TickSeq, hit.At, TraceLogProjection.Locate(source, hit.StatementId, record.TickSeq),
                    TraceLogProjection.HitOf(hit, key, index.Expanded.Contains(key)), null, null, null)
                {
                    Depth = line.Depth,
                    PlaceForm = placeForm,
                    Fresh = fresh,
                    IsAfterFocus = isAfterFocus,
                };
            }

            case TraceTreeLineKind.Variable:
            {
                var hit = (TraceHitEntry)record.Events[current.ItemIndex];
                var variable = TraceLogProjection.VariableAt(hit, new TraceLogHitKey(source.Project.BuildId, record.TickSeq, hit.Seq), index.OpenedValues, line.B);
                return new TraceLogRow(TraceLogRowKind.Variable, record.TickSeq, hit.At, null, null, variable, null, null)
                {
                    Depth = line.Depth,
                    IsAfterFocus = isAfterFocus,
                };
            }

            case TraceTreeLineKind.Wait:
            {
                var wait = record.Events[current.ItemIndex];
                return new TraceLogRow(
                    TraceLogWait.KindOf(wait), record.TickSeq, wait.At, TraceLogProjection.Locate(source, wait.StatementId, record.TickSeq), null, null,
                    TraceLogWait.Of(wait), null)
                {
                    Depth = line.Depth,
                    PlaceForm = placeForm,
                    Fresh = fresh,
                    IsAfterFocus = isAfterFocus,
                };
            }

            case TraceTreeLineKind.SetSwitch:
                return new TraceLogRow(TraceLogRowKind.SetSwitch, record.TickSeq, record.TickAt, null, null, null, null, null)
                {
                    Depth = line.Depth,
                    IsAfterFocus = isAfterFocus,
                    SetSwitch = record.CurrentSet,
                };

            default:
            {
                var loss = record.Losses[current.ItemIndex];
                return new TraceLogRow(
                    TraceLogRowKind.Lost, record.TickSeq, record.TickAt, null, null, null, null,
                    new TraceLogLoss(loss.Origin, loss.Kind, loss.FromTickSeq, loss.ToTickSeq, loss.Count))
                {
                    Depth = line.Depth,
                    IsAfterFocus = isAfterFocus,
                };
            }
        }
    }

    /// <summary>The identity of the row. Null for the notice rows at the head.</summary>
    public static TraceTreeAnchor? AnchorAt(TraceTreeIndex index, int row)
    {
        var lineIndex = row - index.Head.RowCount;
        if ((uint)lineIndex >= (uint)index.Lines.Count)
        {
            return null;
        }

        var line = index.Lines[lineIndex];
        switch (line.Kind)
        {
            case TraceTreeLineKind.Node:
                return new TraceTreeAnchor(index.Nodes[line.A].Entry.NodeId, default, 0, default, 0, 0);

            case TraceTreeLineKind.Fold:
                return new TraceTreeAnchor(index.Nodes[~index.Children[line.A]![line.B]].Entry.NodeId, default, 0, default, 0, 0);

            default:
            {
                var current = index.Events[line.A];
                var (source, record) = index.Entries[current.EntryIndex];
                var item = current.Kind is TraceTreeEventKind.Loss or TraceTreeEventKind.SetSwitch ? (ulong)current.ItemIndex : record.Events[current.ItemIndex].Seq;
                return new TraceTreeAnchor(0, source.Project.BuildId, current.TickSeq, current.Kind, item, line.Kind == TraceTreeLineKind.Variable ? line.B + 1 : 0);
            }
        }
    }

    /// <summary>Where the row of the identity is now (the row number including the notice rows at the head). Null if it left the window. If hidden, the row hiding it.</summary>
    public static int? RowOf(TraceTreeIndex index, TraceTreeAnchor anchor)
    {
        var headRows = index.Head.RowCount;
        if (anchor.NodeId != 0)
        {
            return index.NodeIndexById.TryGetValue(anchor.NodeId, out var nodeIndex) && index.Nodes[nodeIndex].Line >= 0
                ? index.Nodes[nodeIndex].Line + headRows
                : null;
        }

        // Trace events are in ascending tick order. Look up the head of the tick by binary search and go through the same tick in order.
        var events = index.Events;
        var low = 0;
        var high = events.Count;
        while (low < high)
        {
            var mid = (low + high) >> 1;
            if (events[mid].TickSeq < anchor.TickSeq)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        for (var e = low; e < events.Count && events[e].TickSeq == anchor.TickSeq; e++)
        {
            var candidate = events[e];
            if (candidate.Kind != anchor.EventKind)
            {
                continue;
            }

            var (source, record) = index.Entries[candidate.EntryIndex];
            var item = candidate.Kind is TraceTreeEventKind.Loss or TraceTreeEventKind.SetSwitch ? (ulong)candidate.ItemIndex : record.Events[candidate.ItemIndex].Seq;
            if (item == anchor.Item && source.Project.BuildId == anchor.BuildId)
            {
                var line = index.EventLines[e];
                var isOwnLine = index.Lines[line].Kind is not (TraceTreeLineKind.Node or TraceTreeLineKind.Fold);
                return line + headRows + (isOwnLine ? anchor.Offset : 0);
            }
        }

        return null;
    }

    private static TraceLogRow NodeRow(TraceTreeIndex index, TraceTreeLine line)
    {
        var node = index.Nodes[line.A];
        var entry = node.Entry;
        var isIteration = entry.Iteration > 0;
        index.SourcesByBuild.TryGetValue(entry.BuildId, out var source);

        var label = string.Empty;
        var lineNumber = 0;
        var isLoopUnanalyzed = false;
        var map = source?.Project.InstrumentationMap;
        if (map is not null && !node.IsMissing && (uint)entry.EntryStatementId < (uint)map.StatementMappings.Count)
        {
            var location = TraceLogProjection.Locate(source!, entry.EntryStatementId, node.FirstTickSeq);
            lineNumber = location.Line;
            if (!isIteration)
            {
                label = location.Method;
                isLoopUnanalyzed = map.LoopUnanalyzedEntryStatementIds.Contains(entry.EntryStatementId);
            }
        }

        // The project is stated only when it differs from the parent node's (always for a root).
        var showsProject = node.ParentIndex < 0 || index.Nodes[node.ParentIndex].Entry.BuildId != entry.BuildId;

        // Heading values only when folded (if open, the same hit is shown in a row directly under it). They are not the values at the time the method was called
        // but the values of the first hit recorded in that call, so the line number of the hit is attached.
        IReadOnlyList<VariableNode> headline = [];
        var headlineLine = 0;
        var isClosed = index.Closed.Contains(entry.NodeId);
        if (isClosed && !isIteration && source is not null && node.FirstDirectHit >= 0)
        {
            var first = index.Events[node.FirstDirectHit];
            var (firstSource, record) = index.Entries[first.EntryIndex];
            var hit = (TraceHitEntry)record.Events[first.ItemIndex];
            headline = hit.WatchExpressions;
            headlineLine = TraceLogProjection.Locate(firstSource, hit.StatementId, record.TickSeq).Line;
        }

        return new TraceLogRow(isIteration ? TraceLogRowKind.IterationNode : TraceLogRowKind.MethodNode, node.FirstTickSeq, default, null, null, null, null, null)
        {
            Depth = line.Depth,
            Node = new TraceLogNode(
                entry.NodeId, label, lineNumber, entry.Iteration, entry.ThreadId, showsProject ? source?.Project.ProjectName ?? string.Empty : null,
                headline, isClosed, node.EventCount, node.IsOrphan, isLoopUnanalyzed)
            {
                HeadlineLine = headlineLine,
            },
            Fresh = node.LatestTickSeqAtFocus == 0 ? null : FreshOf(node.LatestTickSeqAtFocus, index.FocusTickSeq),
            IsAfterFocus = node.FirstTickSeq > index.FocusTickSeq,
        };
    }

    private static int? FreshOf(ulong tickSeq, ulong focusTickSeq) =>
        tickSeq <= focusTickSeq && focusTickSeq - tickSeq < FreshTicks ? (int)(focusTickSeq - tickSeq) : null;

    private static bool IsSameEntry(ExecutionNodeEntry a, ExecutionNodeEntry b) =>
        a.BuildId == b.BuildId && a.EntryStatementId == b.EntryStatementId && (a.Iteration > 0) == (b.Iteration > 0);

    private static TraceTreeWindowKey WindowKeyOf(TraceLogSource source)
    {
        var records = source.History.Records;
        return new TraceTreeWindowKey(
            source.RunId, source.Project, records.Count, records.Count == 0 ? null : records[0], records.Count == 0 ? null : records[^1], source.History.IsHeadTruncated);
    }

    private static bool IsSameWindow(List<TraceTreeWindowKey> window, IReadOnlyList<TraceLogSource> sources)
    {
        if (window.Count != sources.Count)
        {
            return false;
        }

        for (var i = 0; i < window.Count; i++)
        {
            var before = window[i];
            var now = WindowKeyOf(sources[i]);
            if (before.RunId != now.RunId || !ReferenceEquals(before.Project, now.Project) || before.Count != now.Count
                || !ReferenceEquals(before.First, now.First) || !ReferenceEquals(before.Last, now.Last) || before.IsHeadTruncated != now.IsHeadTruncated)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The sequence at the root level. 0 or more is a trace event index; negative is the bitwise complement of a node index (the same form as the child sequences).</summary>
    private static List<int> OrderTop(List<int> roots, List<int> loose, Span<NodeBuild> builds, List<int> top)
    {
        if (loose.Count == 0)
        {
            foreach (var root in roots)
            {
                top.Add(~root);
            }

            return top;
        }

        // For each trace event, find the last position among the "roots whose first trace event is before it". Trace events are in order, so the position only increases.
        var firstSeqs = new int[roots.Count];
        var byFirstSeq = new int[roots.Count];
        for (var i = 0; i < roots.Count; i++)
        {
            firstSeqs[i] = builds[roots[i]].FirstSeq;
            byFirstSeq[i] = i;
        }

        Array.Sort(firstSeqs, byFirstSeq);
        var anchors = new int[loose.Count];
        var last = -1;
        var next = 0;
        for (var j = 0; j < loose.Count; j++)
        {
            while (next < firstSeqs.Length && firstSeqs[next] < loose[j])
            {
                last = Math.Max(last, byFirstSeq[next]);
                next++;
            }

            anchors[j] = last;
        }

        var cursor = 0;
        for (var position = -1; position < roots.Count; position++)
        {
            if (position >= 0)
            {
                top.Add(~roots[position]);
            }

            while (cursor < loose.Count && anchors[cursor] == position)
            {
                top.Add(loose[cursor]);
                cursor++;
            }
        }

        return top;
    }
}
