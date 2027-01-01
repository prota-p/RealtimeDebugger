using System.Runtime.CompilerServices;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The kind of a Trace Log row.</summary>
public enum TraceLogRowKind
{
    /// <summary>The record of this run is not complete (a loss in the scope of the whole run = the mark of observations that could not be put on the record). The first row at the head.</summary>
    RunNotRecorded,

    /// <summary>Something in the Opened Recording could not be read (an unreadable project, broken lines, no Map). The row after the mark of the run.</summary>
    RecordingNotRead,

    /// <summary>The notice that what is before the head of the window is missing (for anything earlier, see the session files).</summary>
    HeadNotice,

    /// <summary>One TraceHit.</summary>
    Hit,

    /// <summary>One node of the value tree of an expanded hit (flattened into rows of equal height).</summary>
    Variable,

    /// <summary>A thread started waiting at a WaitPoint (the same for finite and infinite).</summary>
    WaitStart,

    /// <summary>A thread left the wait of a WaitPoint (with the reason and the time waited).</summary>
    WaitEnd,

    /// <summary>The Observation Loss carried on the tick (discarded on the debuggee side and in the debugger's tick processing).</summary>
    Lost,

    /// <summary>The current set changed (the first tick processed after the change. One row across projects).</summary>
    SetSwitch,

    /// <summary>A method node of the tree (one call of a method).</summary>
    MethodNode,

    /// <summary>An iteration node of the tree (one iteration of a loop).</summary>
    IterationNode,

    /// <summary>A folded sequence of the tree (one row that groups the nodes in between, where nodes with the same entry statement continue).</summary>
    Fold,
}

/// <summary>How much of the place a hit or wait row states.</summary>
public enum TraceLogPlaceForm
{
    /// <summary>File, line, method, statement (rows in time order, and trace events that do not belong to a node of the tree).</summary>
    Full,

    /// <summary>Only the line number (trace events in the tree. The node states the file and method).</summary>
    Line,
}

/// <summary>The position of the statement a row points to (for jumping and display). FileIndex = -1 for a statement inconsistent with the Map.</summary>
/// <param name="TickSeq">The tick in which the fact occurred (in Recording, where a row click seeks to).</param>
public sealed record TraceLogLocation(Guid RunId, Guid BuildId, string ProjectName, int StatementId, int FileIndex, string File, int Line, string Method, ulong TickSeq);

/// <summary>The identification of a hit (the key of the expansion state). The project, tick, and trace event number of the hit.</summary>
public readonly record struct TraceLogHitKey(Guid BuildId, ulong TickSeq, ulong HitSeq);

/// <param name="Variables">The sequence of values (reordered by the same rule as Values. The expression group → the Locals group). The tree shows all of them when opened.</param>
public sealed record TraceLogHit(TraceLogHitKey Key, int ThreadId, IReadOnlyList<VariableNode> Variables, bool IsExpanded)
{
    /// <summary>The number in the expression group (the evaluation results of expressions written by people) at the head of the sequence. Only these are shown on the row, and 0 means a hit without expressions. The rest is the Locals group.</summary>
    public int ExpressionCount { get; init; }

    /// <summary>Whether the hit occurred under a setting that does not capture Locals (a "not captured" row appears at the end of the opened tree).</summary>
    public bool LocalsNotRecorded { get; init; }

    /// <summary>Whether it can be opened (the opened tree has rows).</summary>
    public bool CanExpand => Variables.Count > 0 || LocalsNotRecorded;

    // The reordered sequence is newly created every time a row is made, so compare by element reference (a row is not redrawn if its value is the same).
    public bool Equals(TraceLogHit? other) =>
        other is not null && Key == other.Key && ThreadId == other.ThreadId && IsExpanded == other.IsExpanded
        && ExpressionCount == other.ExpressionCount && LocalsNotRecorded == other.LocalsNotRecorded
        && (ReferenceEquals(Variables, other.Variables) || Variables.SequenceEqual(other.Variables, ReferenceEqualityComparer.Instance));

    public override int GetHashCode() => HashCode.Combine(Key, ThreadId, IsExpanded, Variables.Count, ExpressionCount);
}

/// <summary>An opened value (the key for opening and closing) in the value tree of an opened hit. The position of the value is the indexes in the root sequence and child sequences joined with `.` (the record does not change, so the position determines the value).</summary>
/// <remarks><see cref="LocalsPath"/> is not a value: it means the Locals group row was toggled from its initial state.</remarks>
public readonly record struct TraceLogValueKey(TraceLogHitKey Hit, string Path)
{
    public const string LocalsPath = "locals";
}

/// <summary>One row of the value tree of an opened hit (a value, or the status row of a recorded sequence).</summary>
/// <param name="Node">The value. For a status row, the sequence.</param>
public sealed record TraceLogVariable(int Depth, VariableNode Node)
{
    /// <summary>The key for opening and closing (the hit that recorded the value, and the position in the tree).</summary>
    public TraceLogValueKey Key { get; init; }

    /// <summary>Whether it has children (can be opened).</summary>
    public bool CanExpand { get; init; }

    /// <summary>Whether it is open.</summary>
    public bool IsExpanded { get; init; }

    /// <summary>The content, if it is the status row after the elements of a recorded sequence (null for a value row).</summary>
    public SequenceStatusRow? SequenceRow { get; init; }

    /// <summary>Whether it is the one row after the root sequence of a hit that did not capture Locals (not a value, and cannot be selected).</summary>
    public bool IsLocalsNotRecorded { get; init; }

    /// <summary>The number of Locals, if it is the group row above them (not a value; opens and closes the group). Null for the other rows.</summary>
    public int? LocalsCount { get; init; }

    /// <summary>Whether it is a value (can be a target of operations).</summary>
    public bool IsValue => SequenceRow is null && !IsLocalsNotRecorded && LocalsCount is null;

    /// <summary>The full text of the expression from the root (assembled the same way as Values). Null for a node without an expression (the child giving the reason the member list could not be made).</summary>
    public string? Expression { get; init; }

    /// <summary>The origin of the root (under the expression group, or under the variable group).</summary>
    public ValueOrigin Origin { get; init; }

    /// <summary>The project of the hit that recorded the value (to look up the statement to add to).</summary>
    public Guid BuildId { get; init; }

    /// <summary>The statement of the hit that recorded the value.</summary>
    public int StatementId { get; init; }
}

/// <summary>The content of a wait row. LimitMs is the limit of the wait (the same value at the start and the end. Null is infinite); only the end of a wait has values for Reason and WaitedMs.</summary>
public sealed record TraceLogWait(int ThreadId, int? LimitMs, WaitEndReason? Reason, int? WaitedMs)
{
    /// <summary>Whether it is an infinite wait (chooses the shape at the head of the row). For both start and end, decided by whether the trace event has a limit.</summary>
    public bool IsInfinite => LimitMs is null;

    /// <summary>Turns a Wait Event into the content of a row.</summary>
    public static TraceLogWait Of(TraceEventEntry wait) => wait switch
    {
        WaitEndEntry end => new(end.ThreadId, end.LimitMs, end.Reason, end.WaitedMs),
        // If not an end, draw it as a start (the same as how KindOf decides the row kind)
        _ => new(wait.ThreadId, (wait as WaitStartEntry)?.LimitMs, null, null),
    };

    /// <summary>The row kind of a Wait Event.</summary>
    public static TraceLogRowKind KindOf(TraceEventEntry wait) => wait is WaitEndEntry ? TraceLogRowKind.WaitEnd : TraceLogRowKind.WaitStart;
}

/// <summary>The content of a lost row. Origin is where it was discarded (the debuggee side, or the debugger's tick processing).</summary>
public sealed record TraceLogLoss(ObservationLossOrigin Origin, ObservationLossKind Kind, ulong FromTickSeq, ulong ToTickSeq, long Count);

/// <summary>The content of a node row of the tree.</summary>
/// <param name="Label">The shortened method name for a method node. Empty for an iteration node (told by the line number and the iteration number). Empty for a node not in the Map.</param>
/// <param name="Line">For an iteration node, the line number of the loop's head statement. For a method node, the line number of the entry statement. 0 if not in the Map.</param>
/// <param name="Iteration">The iteration number (from 1). 0 for a method node.</param>
/// <param name="ProjectName">The project name when the project differs from the parent node's (always for a root). Null if the same.</param>
/// <param name="Headline">The heading values (the Watch Expression values of the first hit directly under it within the window). Only a folded method node has them; empty for the others.</param>
/// <param name="EventCount">The number of trace events under the node (after filtering, within the window). Shown while closed.</param>
/// <param name="IsOrphan">There is no record of the parent (including when there is no record of the node itself).</param>
/// <param name="IsLoopUnanalyzed">A method whose loops could not be analyzed (there are no iteration nodes).</param>
public sealed record TraceLogNode(
    long NodeId,
    string Label,
    int Line,
    long Iteration,
    int ThreadId,
    string? ProjectName,
    IReadOnlyList<VariableNode> Headline,
    bool IsClosed,
    int EventCount,
    bool IsOrphan,
    bool IsLoopUnanalyzed)
{
    /// <summary>The line number of the hit that recorded the heading values (`L46:`). 0 if there are no heading values.</summary>
    public int HeadlineLine { get; init; }

    // The heading values become a new sequence every time a row is made, so compare by element reference (a row is not redrawn if its value is the same).
    public bool Equals(TraceLogNode? other) =>
        other is not null && NodeId == other.NodeId && Label == other.Label && Line == other.Line && Iteration == other.Iteration
        && HeadlineLine == other.HeadlineLine
        && ThreadId == other.ThreadId && ProjectName == other.ProjectName && IsClosed == other.IsClosed && EventCount == other.EventCount
        && IsOrphan == other.IsOrphan && IsLoopUnanalyzed == other.IsLoopUnanalyzed
        && Headline.SequenceEqual(other.Headline, ReferenceEqualityComparer.Instance);

    public override int GetHashCode() => HashCode.Combine(NodeId, IsClosed, EventCount, Headline.Count);
}

/// <summary>The key of an opened sequence (the parent node number, the entry statement). As the window advances, the first node of the sequence is replaced, so it is not remembered by node number.</summary>
public readonly record struct TraceLogFoldKey(long ParentNodeId, Guid BuildId, int EntryStatementId);

/// <summary>The content of the row of a folded sequence.</summary>
/// <param name="Count">The number of grouped nodes.</param>
/// <param name="From">The number of the first grouped node (the iteration number for an iteration node, the node number for a method node).</param>
/// <param name="To">The number of the last grouped node.</param>
/// <param name="IsIteration">A sequence of iteration nodes (the numbers are iteration numbers).</param>
public sealed record TraceLogFold(TraceLogFoldKey Key, int Count, long From, long To, bool IsIteration);

/// <summary>One row of Trace Log. Of the contents per kind, only the applicable one is non-null.</summary>
public sealed record TraceLogRow(
    TraceLogRowKind Kind,
    ulong TickSeq,
    DateTimeOffset At,
    TraceLogLocation? Location,
    TraceLogHit? Hit,
    TraceLogVariable? Variable,
    TraceLogWait? Wait,
    TraceLogLoss? Loss)
{
    /// <summary>The depth in the tree (root = 0). 0 for rows in time order.</summary>
    public int Depth { get; init; }

    public TraceLogNode? Node { get; init; }

    public TraceLogFold? Fold { get; init; }

    /// <summary>For a switch row, the set it changed to.</summary>
    public ObservationSetRef? SetSwitch { get; init; }

    /// <summary>How much of the place a hit or wait row states.</summary>
    public TraceLogPlaceForm PlaceForm { get; init; }

    /// <summary>The same statement as the previous row (hits and waits in time order). The place is not omitted but shown faintly.</summary>
    public bool IsSamePlace { get; init; }

    /// <summary>The Age (how old, counted from the tick of the Focus. 0 is the latest). Null for rows that get no mark.</summary>
    public int? Fresh { get; init; }

    /// <summary>A trace event after the tick of the Focus (for a node, all trace events under it are after).</summary>
    public bool IsAfterFocus { get; init; }

    /// <summary>The "now here" row (the row of the last trace event up to the tick of the Focus, or of the hit of the Focus). The index of the tree marks the former; the pane overlays the rest.</summary>
    public bool IsCursor { get; init; }

    /// <summary>The row of the node or the hit of the Focus. The Focus is not a fact of the row, so the pane overlays it.</summary>
    public bool IsSelected { get; init; }
}

/// <summary>The filter by the current set. Per project (BuildId), the statements that have a row in the current set. The same configuration revision means the same filter (switching the current set also advances the revision).</summary>
internal sealed record TraceLogSetFilter(long Revision, IReadOnlyDictionary<Guid, IReadOnlyDictionary<int, ObservationSetRow>> RowsByBuild)
{
    public bool Equals(TraceLogSetFilter? other) => other is not null && Revision == other.Revision;

    public override int GetHashCode() => Revision.GetHashCode();

    public bool Contains(Guid buildId, int statementId) => RowsByBuild.TryGetValue(buildId, out var rows) && rows.ContainsKey(statementId);
}

/// <summary>A filter. A null dimension does not filter. Only the trace events that satisfy both the place (from project to statement) and the set are kept.</summary>
internal sealed record TraceLogFilter(int? FileIndex, int? MethodIndex, int? StatementId, Guid? BuildId = null, TraceLogSetFilter? Set = null)
{
    public static readonly TraceLogFilter None = new(null, null, null);

    public bool IsActive => IsPlaceActive || Set is not null;

    public bool IsPlaceActive => BuildId is not null || FileIndex is not null || MethodIndex is not null || StatementId is not null;
}

/// <summary>The rows placed before the records (the record of the run is not complete, what could not be read in the Opened Recording, the notice at the head of the window). The same for time order and the tree.</summary>
/// <param name="Unrecorded">The marks of observations that could not be put on the record of the run (if not empty, one row is shown at the head).</param>
/// <param name="ReadIssues">What could not be read in the Opened Recording (if not empty, one row is shown after the mark of the run). Empty for live.</param>
/// <param name="IsHeadTruncated">What is before the head of the window is missing (shows the notice row).</param>
/// <param name="End">The end of the run being drawn. If it was disconnected without a signal, "unknown after the last tick" is added to the row of the run's mark.</param>
/// <param name="NodeReadIssue">The node records that could not be read in the Opened Recording (if any, shown in the same single row as <paramref name="ReadIssues"/>). Null for live.</param>
internal sealed record TraceLogHead(
    IReadOnlyList<UnrecordedObservation> Unrecorded,
    IReadOnlyList<RecordingProjectReadIssue> ReadIssues,
    bool IsHeadTruncated,
    RunEnd? End,
    RecordingNodeReadIssue? NodeReadIssue = null)
{
    public static readonly TraceLogHead None = new([], [], false, null);

    /// <summary>Whether to show the mark of the run in one row at the head (there is a mark of the run, or it was disconnected without a signal). Losses only in the session files are shown too.</summary>
    public bool HasRunNotice => Unrecorded.Count > 0 || End is { Kind: RunEndKind.Disconnected };

    /// <summary>Whether the record of this screen is not complete (losses only in the session files are not counted. <see cref="RunState.IsIncomplete"/>).</summary>
    public bool IsRecordIncomplete => RunState.IsIncomplete(Unrecorded, End);

    /// <summary>Whether there is anything that could not be read in the Opened Recording (a project or nodes).</summary>
    public bool HasRecordingNotRead => ReadIssues.Count > 0 || NodeReadIssue is not null;

    public int RowCount => (HasRunNotice ? 1 : 0) + (HasRecordingNotRead ? 1 : 0) + (IsHeadTruncated ? 1 : 0);

    /// <summary>The notice row at position row from the head. Outside the range, falls back to the notice at the head of the window (never throws).</summary>
    public TraceLogRow RowAt(int row)
    {
        if (HasRunNotice)
        {
            if (row == 0)
            {
                return new TraceLogRow(TraceLogRowKind.RunNotRecorded, 0, default, null, null, null, null, null);
            }

            row--;
        }

        if (HasRecordingNotRead && row == 0)
        {
            return new TraceLogRow(TraceLogRowKind.RecordingNotRead, 0, default, null, null, null, null, null);
        }

        return new TraceLogRow(TraceLogRowKind.HeadNotice, 0, default, null, null, null, null, null);
    }
}

/// <summary>The source for one project. The history is a copy of the Flight Recorder's window (a sequence of references to records).</summary>
internal sealed record TraceLogSource(Guid RunId, RunProjectState Project, TraceTickHistory History);

/// <summary>What one row within a tick is made from (a trace event, a loss, or a switch of the current set).</summary>
/// <param name="Part">The index of the per-project record within the tick (<see cref="TraceLogTick.Parts"/>).</param>
/// <param name="Index">The position in the record's <c>Events</c> (<c>Losses</c> for a loss). 0 for a switch.</param>
/// <param name="IsSetSwitch">A switch of the current set (one per tick. Before the trace events of the tick).</param>
internal readonly record struct TraceLogItem(int Part, bool IsLoss, int Index, bool IsSetSwitch = false);

/// <summary>
/// The records of one tick (per project). The sequence of trace events and losses (<see cref="Items"/>) is in number order across projects.
/// A loss is placed at the number where dropping began (after the last trace event before that number), and a loss without a number at the end of the tick.
/// </summary>
/// <remarks>The sequence is made and kept when first read (time order reads only the visible ticks). Records are immutable, so the same set of records gives the same sequence.</remarks>
internal sealed record TraceLogTick(ulong TickSeq, DateTimeOffset TickAt, (TraceLogSource Source, TraceTickRecord Record)[] Parts)
{
    private List<TraceLogItem>? _items;

    public IReadOnlyList<TraceLogItem> Items
    {
        get
        {
            if (_items is null)
            {
                var items = new List<TraceLogItem>();
                AppendOrder(Parts, items);
                _items = items;
            }

            return _items;
        }
    }

    /// <summary>Whether the tick has the record of only one project (checks whether the tick of the previous index can be carried over).</summary>
    public bool IsOnly(TraceTickRecord record) => Parts.Length == 1 && ReferenceEquals(Parts[0].Record, record);

    /// <summary>Whether it is the same set of records (compared by reference).</summary>
    public bool HasSameRecords(TraceLogTick other)
    {
        if (Parts.Length != other.Parts.Length)
        {
            return false;
        }

        for (var i = 0; i < Parts.Length; i++)
        {
            if (!ReferenceEquals(Parts[i].Record, other.Parts[i].Record))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Appends the sequence of the set of records of one tick to the end of <paramref name="into"/> (the tree reuses the container, so nothing is allocated here. Allocates only when there are losses).</summary>
    internal static void AppendOrder(ReadOnlySpan<(TraceLogSource Source, TraceTickRecord Record)> parts, List<TraceLogItem> into)
    {
        // A switch of the current set is one row per tick (the records of all projects state the same set). Place it before the trace events of the tick
        for (var p = 0; p < parts.Length; p++)
        {
            if (parts[p].Record.CurrentSet is not null)
            {
                into.Add(new TraceLogItem(p, false, 0, IsSetSwitch: true));
                break;
            }
        }

        if (parts.Length == 1 && parts[0].Record.Losses.Count == 0)
        {
            // Most ticks have this form (one project, no losses). The order of the record is itself the number order.
            var only = parts[0].Record.Events.Count;
            for (var e = 0; e < only; e++)
            {
                into.Add(new TraceLogItem(0, false, e));
            }

            return;
        }

        List<(ulong Key, int Part, int Index)>? losses = null;
        for (var p = 0; p < parts.Length; p++)
        {
            var record = parts[p].Record;
            for (var l = 0; l < record.Losses.Count; l++)
            {
                (losses ??= []).Add((record.Losses[l].FirstSeq ?? ulong.MaxValue, p, l));
            }
        }

        if (losses is { Count: > 1 })
        {
            // Losses at the same position keep the order of the record (List.Sort is not stable, so compare by position).
            losses = [.. losses.OrderBy(loss => loss.Key)];
        }

        var lossCount = losses?.Count ?? 0;
        Span<int> cursors = parts.Length <= 16 ? stackalloc int[parts.Length] : new int[parts.Length];
        var nextLoss = 0;
        while (true)
        {
            // The sequence of each project is in number order, so take the smallest number among the heads (there are few projects).
            var best = -1;
            var bestSeq = ulong.MaxValue;
            for (var p = 0; p < parts.Length; p++)
            {
                var events = parts[p].Record.Events;
                if (cursors[p] < events.Count && events[cursors[p]].Seq < bestSeq)
                {
                    best = p;
                    bestSeq = events[cursors[p]].Seq;
                }
            }

            if (nextLoss < lossCount && (best < 0 || losses![nextLoss].Key <= bestSeq))
            {
                var loss = losses![nextLoss++];
                into.Add(new TraceLogItem(loss.Part, true, loss.Index));
                continue;
            }

            if (best < 0)
            {
                return;
            }

            into.Add(new TraceLogItem(best, false, cursors[best]++));
        }
    }
}

/// <summary>
/// The index of rows over the whole window. With the cumulative sums of the number of rows per tick, looks up by binary search which tick, and where in it, the i-th row is.
/// The content of rows is not made here (<see cref="TraceLogProjection.RowAt"/> makes only the visible rows).
/// </summary>
/// <remarks>
/// It is the output of a projection (an immutable value), so it is a record (the discipline that classes in Projections/ are limited to static).
/// Records are immutable, so the number of rows for the same records and the same filter does not change. Given the previous index, copies the row counts of ticks whose set of records is the same by reference and
/// counts only the new ticks (only eviction at the head of the window and addition at the end occur, so it is enough to match the two from the head).
/// </remarks>
internal sealed record TraceLogIndex
{
    internal readonly record struct Entry(TraceLogTick Tick, int BaseRows, int Rows);

    private readonly Entry[] _entries;
    private readonly int[] _rowStarts;

    internal TraceLogIndex(
        TraceLogFilter filter,
        IReadOnlySet<TraceLogHitKey> expanded,
        Entry[] entries,
        int[] rowStarts,
        int rowCount,
        bool isHeadTruncated,
        int evictedRowCount,
        IReadOnlyList<UnrecordedObservation> unrecorded,
        IReadOnlyList<RecordingProjectReadIssue> readIssues,
        RunEnd? end = null,
        RecordingNodeReadIssue? nodeReadIssue = null)
    {
        Filter = filter;
        Expanded = expanded;
        _entries = entries;
        _rowStarts = rowStarts;
        RowCount = rowCount;
        EvictedRowCount = evictedRowCount;
        Head = new TraceLogHead(unrecorded, readIssues, isHeadTruncated, end, nodeReadIssue);
    }

    public static readonly TraceLogIndex Empty = new(TraceLogFilter.None, new HashSet<TraceLogHitKey>(), [], [], 0, false, 0, [], []);

    public TraceLogFilter Filter { get; }

    /// <summary>The expanded hits. The set at the time the index was made (the pane rebuilds the index after a change).</summary>
    public IReadOnlySet<TraceLogHitKey> Expanded { get; }

    /// <summary>The opened values in the value trees of opened hits. The set at the time the index was made.</summary>
    public IReadOnlySet<TraceLogValueKey> OpenedValues { get; init; } = TraceLogProjection.NoOpenedValues;

    /// <summary>The number of all rows (including notice rows and expanded value trees).</summary>
    public int RowCount { get; }

    /// <summary>The rows placed before the records (the mark of the run, what could not be read in the Recording, the notice at the head of the window).</summary>
    public TraceLogHead Head { get; }

    public bool IsHeadTruncated => Head.IsHeadTruncated;

    public IReadOnlyList<UnrecordedObservation> Unrecorded => Head.Unrecorded;

    public RunEnd? End => Head.End;

    public bool HasRunNotice => Head.HasRunNotice;

    public bool IsRecordIncomplete => Head.IsRecordIncomplete;

    public IReadOnlyList<RecordingProjectReadIssue> ReadIssues => Head.ReadIssues;

    /// <summary>The number of rows placed before the records.</summary>
    public int HeadRowCount => Head.RowCount;

    /// <summary>The number of rows at the head that were in the previous index and are gone now (used to correct the scroll position while following is off).</summary>
    public int EvictedRowCount { get; }

    public int EntryCount => _entries.Length;

    internal Entry EntryAt(int index) => _entries[index];

    /// <summary>The row number of the tick's first row (not including notice rows).</summary>
    internal int RowStartAt(int index) => _rowStarts[index];

    /// <summary>The index of the tick to which the i-th row (the row number excluding notice rows) belongs, and the row position within the tick.</summary>
    internal (int EntryIndex, int Offset) Locate(int row)
    {
        var low = 0;
        var high = _entries.Length - 1;
        while (low < high)
        {
            var mid = (low + high + 1) >> 1;
            if (_rowStarts[mid] <= row)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return (low, row - _rowStarts[low]);
    }
}

/// <summary>The mapping from the window of the Flight Recorder + Focus → the index and rows of Trace Log. Pure functions.</summary>
internal static class TraceLogProjection
{
    /// <summary>
    /// Finds the "now here" row (the row number including notice rows), by the same rule as the tree: the row of the hit of the Focus, or if there is none (or the filter leaves it out),
    /// the row of the last trace event (hit, wait) up to the tick of the Focus. Losses and set switches are not trace events, so they are never "now here". Null if there is no such row.
    /// </summary>
    public static int? Cursor(TraceLogIndex index, ulong tickSeq, TraceLogHitKey? focusHit = null)
    {
        if (focusHit is { } hit && LastEventRow(index, hit.TickSeq, hit) is { } hitRow)
        {
            return hitRow;
        }

        return LastEventRow(index, tickSeq, only: null);
    }

    // Ticks are in ascending order, so search from the end (in LIVE the tick of the Focus is the latest = near the end).
    private static int? LastEventRow(TraceLogIndex index, ulong tickSeq, TraceLogHitKey? only)
    {
        for (var i = index.EntryCount - 1; i >= 0; i--)
        {
            var entry = index.EntryAt(i);
            if (entry.Tick.TickSeq > tickSeq)
            {
                continue;
            }

            if (only is not null && entry.Tick.TickSeq < tickSeq)
            {
                return null;
            }

            if (entry.Rows > 0 && LastEventOffset(index, entry.Tick, only) is { } offset)
            {
                return index.RowStartAt(i) + index.HeadRowCount + offset;
            }
        }

        return null;
    }

    // The position within the tick of the last trace event after filtering (of the given hit, if any).
    private static int? LastEventOffset(TraceLogIndex index, TraceLogTick tick, TraceLogHitKey? only)
    {
        int? found = null;
        var offset = 0;
        foreach (var item in tick.Items)
        {
            if (item.IsLoss || item.IsSetSwitch)
            {
                offset++;
                continue;
            }

            var (source, record) = tick.Parts[item.Part];
            var traceEvent = record.Events[item.Index];
            if (!Matches(source, traceEvent.StatementId, index.Filter))
            {
                continue;
            }

            var hit = traceEvent as TraceHitEntry;
            var key = new TraceLogHitKey(source.Project.BuildId, tick.TickSeq, traceEvent.Seq);
            if (only is null || (hit is not null && key == only))
            {
                found = offset;
            }

            offset += 1 + (hit is not null && index.Expanded.Contains(key) ? ValueRowCount(hit, key, index.OpenedValues) : 0);
        }

        return found;
    }

    /// <summary>Makes the index from the record sequences of the window (several projects are grouped per tick). If there is a previous index, carries over the row counts.</summary>
    /// <param name="unrecorded">The marks of observations that could not be put on the record, for the run being drawn (a fact that does not disappear, so shown at the head regardless of the window and filter).</param>
    public static TraceLogIndex BuildIndex(
        IReadOnlyList<TraceLogSource> sources,
        TraceLogFilter filter,
        IReadOnlySet<TraceLogHitKey> expanded,
        TraceLogIndex? previous,
        IReadOnlyList<UnrecordedObservation>? unrecorded = null,
        IReadOnlyList<RecordingProjectReadIssue>? readIssues = null,
        RunEnd? end = null,
        RecordingNodeReadIssue? nodeReadIssue = null,
        IReadOnlySet<TraceLogValueKey>? openedValues = null)
    {
        openedValues ??= NoOpenedValues;
        var reusable = previous is not null && previous.Filter == filter ? previous : null;
        var merged = Merge(sources, reusable);

        var entries = new TraceLogIndex.Entry[merged.Count];
        var rowStarts = new int[merged.Count];
        var isHeadTruncated = sources.Any(source => source.History.IsHeadTruncated);
        // The cumulative sums do not include the head rows (the mark of the run, notices) (RowAt subtracts the head rows first). Only the total row count includes them.
        var rows = 0;
        var previousCursor = 0;
        var evictedRows = 0;
        var matchedPrevious = false;

        for (var i = 0; i < merged.Count; i++)
        {
            var tick = merged[i];
            int? reusedBaseRows = null;
            if (reusable is not null)
            {
                // Match the previous index from the head. What is skipped until reaching a tick with the same set of records is the rows evicted at the head of the window.
                while (previousCursor < reusable.EntryCount)
                {
                    var candidate = reusable.EntryAt(previousCursor);
                    if (candidate.Tick.TickSeq == tick.TickSeq && (ReferenceEquals(candidate.Tick, tick) || candidate.Tick.HasSameRecords(tick)))
                    {
                        // Carry over the sequence already made too.
                        tick = candidate.Tick;
                        reusedBaseRows = candidate.BaseRows;
                        matchedPrevious = true;
                        previousCursor++;
                        break;
                    }

                    if (candidate.Tick.TickSeq >= tick.TickSeq)
                    {
                        break;
                    }

                    if (!matchedPrevious)
                    {
                        evictedRows += candidate.Rows;
                    }

                    previousCursor++;
                }
            }

            var baseRows = reusedBaseRows ?? CountBaseRows(tick, filter);
            var extraRows = expanded.Count == 0 ? 0 : CountExpandedRows(tick, filter, expanded, openedValues);
            entries[i] = new TraceLogIndex.Entry(tick, baseRows, baseRows + extraRows);
            rowStarts[i] = rows;
            rows += baseRows + extraRows;
        }

        unrecorded ??= [];
        readIssues ??= [];
        var hasRunNotice = unrecorded.Count > 0 || end is { Kind: RunEndKind.Disconnected };
        var headRows = (hasRunNotice ? 1 : 0) + (readIssues.Count > 0 || nodeReadIssue is not null ? 1 : 0) + (isHeadTruncated ? 1 : 0);
        return new TraceLogIndex(filter, expanded, entries, rowStarts, rows + headRows, isHeadTruncated, reusable is null ? 0 : evictedRows, unrecorded, readIssues, end, nodeReadIssue)
        {
            OpenedValues = openedValues,
        };
    }

    /// <summary>Makes the i-th row. Called only for visible rows. Out of range or inconsistent, falls back to a notice row at the head (never throws).</summary>
    public static TraceLogRow RowAt(TraceLogIndex index, int row)
    {
        if (row < index.HeadRowCount || row >= index.RowCount)
        {
            return index.Head.RowAt(row);
        }

        var (entryIndex, offset) = index.Locate(row - index.HeadRowCount);
        var tick = index.EntryAt(entryIndex).Tick;
        var filter = index.Filter;
        var items = tick.Items;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var (source, record) = tick.Parts[item.Part];
            if (item.IsSetSwitch)
            {
                if (offset == 0)
                {
                    return new TraceLogRow(TraceLogRowKind.SetSwitch, tick.TickSeq, tick.TickAt, null, null, null, null, null) { SetSwitch = record.CurrentSet };
                }

                offset--;
                continue;
            }

            if (item.IsLoss)
            {
                if (offset == 0)
                {
                    var loss = record.Losses[item.Index];
                    return new TraceLogRow(
                        TraceLogRowKind.Lost, tick.TickSeq, tick.TickAt, null, null, null, null,
                        new TraceLogLoss(loss.Origin, loss.Kind, loss.FromTickSeq, loss.ToTickSeq, loss.Count));
                }

                offset--;
                continue;
            }

            var traceEvent = record.Events[item.Index];
            if (!Matches(source, traceEvent.StatementId, filter))
            {
                continue;
            }

            if (traceEvent is not TraceHitEntry hit)
            {
                if (offset == 0)
                {
                    return new TraceLogRow(
                        TraceLogWait.KindOf(traceEvent), tick.TickSeq, traceEvent.At, Locate(source, traceEvent.StatementId, tick.TickSeq), null, null,
                        TraceLogWait.Of(traceEvent), null);
                }

                offset--;
                continue;
            }

            var key = new TraceLogHitKey(source.Project.BuildId, tick.TickSeq, hit.Seq);
            var isExpanded = index.Expanded.Contains(key);
            if (offset == 0)
            {
                return new TraceLogRow(
                    TraceLogRowKind.Hit, tick.TickSeq, hit.At, Locate(source, hit.StatementId, tick.TickSeq),
                    HitOf(hit, key, isExpanded), null, null, null);
            }

            offset--;
            if (isExpanded)
            {
                var treeRows = ValueRowCount(hit, key, index.OpenedValues);
                if (offset < treeRows)
                {
                    return new TraceLogRow(TraceLogRowKind.Variable, tick.TickSeq, hit.At, null, null, VariableAt(hit, key, index.OpenedValues, offset), null, null);
                }

                offset -= treeRows;
            }
        }

        return index.Head.RowAt(row);
    }

    /// <summary>The trace events after filtering + Observation Loss + the switch of the current set (not including expanded value trees).</summary>
    private static int CountBaseRows(TraceLogTick tick, TraceLogFilter filter)
    {
        var content = 0;
        var hasSetSwitch = false;
        foreach (var (source, record) in tick.Parts)
        {
            content += record.Losses.Count;
            hasSetSwitch |= record.CurrentSet is not null;
            var events = record.Events;
            for (var i = 0; i < events.Count; i++)
            {
                if (Matches(source, events[i].StatementId, filter))
                {
                    content++;
                }
            }
        }

        // Show the switch regardless of the filter (so that the reader can tell under which set the hits remaining after filtering are)
        return content + (hasSetSwitch ? 1 : 0);
    }

    private static int CountExpandedRows(TraceLogTick tick, TraceLogFilter filter, IReadOnlySet<TraceLogHitKey> expanded, IReadOnlySet<TraceLogValueKey> openedValues)
    {
        var rows = 0;
        foreach (var key in expanded)
        {
            if (key.TickSeq != tick.TickSeq)
            {
                continue;
            }

            foreach (var (source, record) in tick.Parts)
            {
                if (key.BuildId == source.Project.BuildId && record.FindEvent(key.HitSeq) is TraceHitEntry hit && Matches(source, hit.StatementId, filter))
                {
                    rows += ValueRowCount(hit, key, openedValues);
                }
            }
        }

        return rows;
    }

    /// <summary>The row of a hit. Attaches the sequence of values and the number in the expression group at the head.</summary>
    internal static TraceLogHit HitOf(TraceHitEntry hit, TraceLogHitKey key, bool isExpanded)
    {
        var arranged = Arrange(hit);
        return new TraceLogHit(key, hit.ThreadId, arranged.Ordered, isExpanded) { ExpressionCount = arranged.ExpressionCount, LocalsNotRecorded = hit.LocalsNotRecorded };
    }

    /// <summary>
    /// The sequence of the values of a hit. The same rule as Values (<see cref="ValuesProjection.OrderRoots"/>. The expression group → the variable group, where expressions are roots with short names).
    /// If the order does not change, returns the hit's sequence as is.
    /// </summary>
    /// <remarks>The reordered sequence is remembered per hit (so that rebuilding it on every redraw does not make a difference in the reference comparison of rows). The order is determined by the record alone, so it is not rebuilt even if the configuration changes.</remarks>
    private static OrderedVariablesEntry Arrange(TraceHitEntry hit)
    {
        if (OrderedCache.TryGetValue(hit, out var cached))
        {
            return cached;
        }

        var roots = ValuesProjection.OrderRoots(hit);
        var ordered = new VariableNode[roots.Count];
        var expressions = 0;
        var unchanged = hit.WatchExpressions.Count == 0 && roots.Count == hit.Locals.Count;
        for (var i = 0; i < roots.Count; i++)
        {
            expressions += roots[i].Origin == ValueOrigin.WatchExpression ? 1 : 0;
            unchanged = unchanged && ReferenceEquals(hit.Locals[i], roots[i].Node);
            ordered[i] = roots[i].Node;
        }

        var entry = new OrderedVariablesEntry(unchanged ? hit.Locals : ordered, expressions);
        OrderedCache.AddOrUpdate(hit, entry);
        return entry;
    }

    private sealed record OrderedVariablesEntry(IReadOnlyList<VariableNode> Ordered, int ExpressionCount);

    // The key is the hit (a fact, so it is never rebuilt). When the hit leaves the window and is discarded, the entry disappears with it.
    private static readonly ConditionalWeakTable<TraceHitEntry, OrderedVariablesEntry> OrderedCache = new();

    internal static bool Matches(TraceLogSource source, int statementId, TraceLogFilter filter)
    {
        if (!filter.IsActive)
        {
            return true;
        }

        if (filter.Set is { } set && !set.Contains(source.Project.BuildId, statementId))
        {
            return false;
        }

        if (!filter.IsPlaceActive)
        {
            return true;
        }

        if (filter.BuildId is { } buildId && source.Project.BuildId != buildId)
        {
            return false;
        }

        var statements = source.Project.InstrumentationMap.StatementMappings;
        if ((uint)statementId >= (uint)statements.Count)
        {
            return false;
        }

        if (filter.StatementId is { } focusedStatement)
        {
            return statementId == focusedStatement;
        }

        var statement = statements[statementId];
        return (filter.FileIndex is not { } fileIndex || statement.FileId == fileIndex)
            && (filter.MethodIndex is not { } methodIndex || statement.MethodId == methodIndex);
    }

    internal static TraceLogLocation Locate(TraceLogSource source, int statementId, ulong tickSeq)
    {
        var project = source.Project;
        var map = project.InstrumentationMap;
        if ((uint)statementId >= (uint)map.StatementMappings.Count)
        {
            return new TraceLogLocation(source.RunId, project.BuildId, project.ProjectName, statementId, -1, string.Empty, 0, string.Empty, tickSeq);
        }

        var statement = map.StatementMappings[statementId];
        var file = (uint)statement.FileId < (uint)map.FileMappings.Count ? map.FileMappings[statement.FileId] : null;
        // One call makes one row, so the shared prefix is also computed once here.
        var method = file is not null && (uint)statement.MethodId < (uint)file.MethodMappings.Count
            ? MethodDisplayName.Shorten(file.MethodMappings[statement.MethodId].MethodName, MethodDisplayName.SharedPrefixLength(file.MethodMappings))
            : string.Empty;

        return new TraceLogLocation(
            source.RunId, project.BuildId, project.ProjectName, statementId,
            file is null ? -1 : statement.FileId, file?.FileRelativePath ?? string.Empty, statement.Span.StartLine, method, tickSeq);
    }

    /// <summary>
    /// Groups the records of several projects per tick (ascending ticks. Records of the same tick are in the order of the sources).
    /// With one project, carries over the ticks of the previous index with the same record (along with the sequences already made) (so that all ticks are not rebuilt every time one tick advances).
    /// </summary>
    internal static IReadOnlyList<TraceLogTick> Merge(IReadOnlyList<TraceLogSource> sources, TraceLogIndex? previous = null)
    {
        if (sources.Count == 1)
        {
            var only = sources[0];
            var records = only.History.Records;
            var single = new TraceLogTick[records.Count];
            var cursor = 0;
            for (var i = 0; i < records.Count; i++)
            {
                var record = records[i];
                TraceLogTick? kept = null;
                while (previous is not null && cursor < previous.EntryCount)
                {
                    var candidate = previous.EntryAt(cursor).Tick;
                    if (candidate.TickSeq > record.TickSeq)
                    {
                        break;
                    }

                    cursor++;
                    if (candidate.TickSeq == record.TickSeq)
                    {
                        kept = candidate.IsOnly(record) ? candidate : null;
                        break;
                    }
                }

                single[i] = kept ?? new TraceLogTick(record.TickSeq, record.TickAt, [(only, record)]);
            }

            return single;
        }

        var sorted = MergeParts(sources);
        var ticks = new List<TraceLogTick>();
        var start = 0;
        for (var i = 1; i <= sorted.Count; i++)
        {
            if (i == sorted.Count || sorted[i].Record.TickSeq != sorted[start].Record.TickSeq)
            {
                var first = sorted[start].Record;
                ticks.Add(new TraceLogTick(first.TickSeq, first.TickAt, [.. sorted.GetRange(start, i - start)]));
                start = i;
            }
        }

        return ticks;
    }

    /// <summary>Puts the records of several projects into one sequence (ascending ticks. Records of the same tick are in the order of the sources).</summary>
    internal static List<(TraceLogSource Source, TraceTickRecord Record)> MergeParts(IReadOnlyList<TraceLogSource> sources)
    {
        if (sources.Count == 1)
        {
            var only = sources[0];
            var records = only.History.Records;
            var single = new List<(TraceLogSource Source, TraceTickRecord Record)>(records.Count);
            for (var i = 0; i < records.Count; i++)
            {
                single.Add((only, records[i]));
            }

            return single;
        }

        var all = new List<(TraceLogSource Source, TraceTickRecord Record)>();
        foreach (var source in sources)
        {
            foreach (var record in source.History.Records)
            {
                all.Add((source, record));
            }
        }

        // OrderBy is a stable sort. The same tick keeps the order of the sources.
        return [.. all.OrderBy(pair => pair.Record.TickSeq)];
    }

    /// <summary>The empty "opened values" (no value is open).</summary>
    internal static readonly IReadOnlySet<TraceLogValueKey> NoOpenedValues = new HashSet<TraceLogValueKey>();

    /// <summary>
    /// The number of rows of the value tree of an opened hit: expressions → the Locals group row → Locals (only while the group is open). Children only under opened values (opened one level at a time).
    /// The order of children is the same as Values: for a recorded sequence, elements → the status row (only when not everything could be recorded).
    /// </summary>
    /// <remarks>A hit that did not capture Locals has one "not captured" row in place of the group row.</remarks>
    internal static int ValueRowCount(TraceHitEntry hit, TraceLogHitKey key, IReadOnlySet<TraceLogValueKey> opened)
    {
        var (nodes, expressions) = Arrange(hit);
        var rows = CountRows(nodes, 0, expressions, key, opened, prefix: null) + (hit.LocalsNotRecorded ? 1 : 0);
        if (nodes.Count > expressions)
        {
            rows += 1 + (IsLocalsOpen(key, expressions, opened) ? CountRows(nodes, expressions, nodes.Count, key, opened, prefix: null) : 0);
        }

        return rows;
    }

    // Without expressions, the hit is opened to read Locals, so the group starts open.
    private static bool IsLocalsOpen(TraceLogHitKey hit, int expressionCount, IReadOnlySet<TraceLogValueKey> opened) =>
        opened.Contains(new TraceLogValueKey(hit, TraceLogValueKey.LocalsPath)) != (expressionCount == 0);

    private static int CountRows(IReadOnlyList<VariableNode> nodes, int start, int end, TraceLogHitKey hit, IReadOnlySet<TraceLogValueKey> opened, string? prefix)
    {
        var count = end - start;
        if (opened.Count == 0)
        {
            return count;
        }

        for (var i = start; i < end; i++)
        {
            var node = nodes[i];
            if (CanExpand(node) && PathOf(prefix, i) is var path && opened.Contains(new TraceLogValueKey(hit, path)))
            {
                count += CountRows(node.Children, 0, node.Children.Count, hit, opened, path) + (HasStatusRow(node) ? 1 : 0);
            }
        }

        return count;
    }

    /// <summary>The row at position offset from the top in the value tree of an opened hit (with the full text of the expression and the statement that recorded the value).</summary>
    internal static TraceLogVariable? VariableAt(TraceHitEntry hit, TraceLogHitKey key, IReadOnlySet<TraceLogValueKey> opened, int offset)
    {
        var (nodes, expressions) = Arrange(hit);
        var walk = new ValueWalk(key, opened, hit.StatementId);
        if (walk.At(nodes, 0, expressions, ref offset, depth: 0, prefix: null, parentExpression: null, castTypeName: string.Empty, ValueOrigin.WatchExpression) is { } expression)
        {
            return expression;
        }

        var group = new TraceLogVariable(0, NotAValue)
        {
            Key = new TraceLogValueKey(key, TraceLogValueKey.LocalsPath),
            Origin = ValueOrigin.Local,
            BuildId = key.BuildId,
            StatementId = hit.StatementId,
        };
        if (nodes.Count > expressions)
        {
            var isOpen = IsLocalsOpen(key, expressions, opened);
            if (offset == 0)
            {
                return group with { LocalsCount = nodes.Count - expressions, CanExpand = true, IsExpanded = isOpen };
            }

            offset--;
            if (isOpen && walk.At(nodes, expressions, nodes.Count, ref offset, depth: 1, prefix: null, parentExpression: null, castTypeName: string.Empty, ValueOrigin.Local) is { } local)
            {
                return local;
            }
        }

        return hit.LocalsNotRecorded && offset == 0 ? group with { IsLocalsNotRecorded = true } : null;
    }

    private static readonly VariableNode NotAValue = new(string.Empty, string.Empty, string.Empty, VariableKind.Unspecified, []);

    // Traverses only under opened values. Expressions are assembled only for what was traversed from the root (child expressions use the same ValueNode.ChildExpression as Values).
    private readonly record struct ValueWalk(TraceLogHitKey Hit, IReadOnlySet<TraceLogValueKey> Opened, int StatementId)
    {
        public TraceLogVariable? At(
            IReadOnlyList<VariableNode> nodes, int start, int end, ref int offset, int depth, string? prefix, string? parentExpression, string castTypeName, ValueOrigin origin)
        {
            for (var i = start; i < end; i++)
            {
                var node = nodes[i];
                var path = PathOf(prefix, i);
                var key = new TraceLogValueKey(Hit, path);
                var canExpand = CanExpand(node);
                var isExpanded = canExpand && Opened.Contains(key);
                var expression = ExpressionOf(node, parentExpression, castTypeName);
                if (offset == 0)
                {
                    return new TraceLogVariable(depth, node)
                    {
                        Key = key,
                        CanExpand = canExpand,
                        IsExpanded = isExpanded,
                        Expression = expression,
                        Origin = origin,
                        BuildId = Hit.BuildId,
                        StatementId = StatementId,
                    };
                }

                offset--;
                if (!isExpanded)
                {
                    continue;
                }

                if (At(node.Children, 0, node.Children.Count, ref offset, depth + 1, path, expression ?? string.Empty, node.ChildCastTypeName, origin) is { } child)
                {
                    return child;
                }

                if (RecordedSequence.IsTaken(node, out var sequence) && RecordedSequence.HasStatusRow(sequence))
                {
                    if (offset == 0)
                    {
                        return new TraceLogVariable(depth + 1, node)
                        {
                            Key = new TraceLogValueKey(Hit, path + ".status"),
                            SequenceRow = new SequenceStatusRow(expression ?? string.Empty, sequence, node.Children.Count, IsRecorded: true),
                            Origin = origin,
                            BuildId = Hit.BuildId,
                            StatementId = StatementId,
                        };
                    }

                    offset--;
                }
            }

            return null;
        }
    }

    private static bool HasStatusRow(VariableNode node) => RecordedSequence.IsTaken(node, out var sequence) && RecordedSequence.HasStatusRow(sequence);

    private static bool CanExpand(VariableNode node) => node.Children.Count > 0 || HasStatusRow(node);

    private static string PathOf(string? prefix, int index) =>
        prefix is null ? index.ToString(System.Globalization.CultureInfo.InvariantCulture) : prefix + "." + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // A reason child (no name, could not be evaluated) has no expression.
    private static string? ExpressionOf(VariableNode node, string? parentExpression, string castTypeName) =>
        node.Name.Length == 0 ? null
        : parentExpression is null ? node.Name
        : ValueNode.ChildExpression(parentExpression, node, castTypeName);
}
