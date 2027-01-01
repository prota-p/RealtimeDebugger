using System.Numerics;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The kind of a Timeline track (a sequence of samples keyed by tick). Plugin Tracks are placed in the same form too (ui/overview.md「プラグインの拡張点」).</summary>
internal enum TimelineTrackKind
{
    /// <summary>The amount of activity (the maximum number of statements hit in the ticks of the column).</summary>
    Activity,

    /// <summary>Whether the unit of the Focus was hit.</summary>
    Hits,
}

internal enum TimelineMarkerKind
{
    /// <summary>The tick in which a thread started waiting at a WaitPoint.</summary>
    WaitStart,

    /// <summary>The tick in which a thread left the wait of a WaitPoint.</summary>
    WaitEnd,

    /// <summary>The window (range) in which execution facts were discarded on the debuggee side.</summary>
    Loss,

    /// <summary>The tick in which the current set changed (the first tick processed after the change).</summary>
    SetSwitch,

    /// <summary>The tick at which a Recording containing this run was cut out.</summary>
    Freeze,

    RunStart,

    RunEnd,
}

/// <summary>The boundary at the head of the window (nothing remains before it). One per layer.</summary>
internal enum TimelineBoundaryKind
{
    /// <summary>The retention boundary of Layer 1 (Activity Diff).</summary>
    Activity,

    /// <summary>The retention boundary of Layer 2 (Trace Tick Record).</summary>
    Trace,
}

/// <summary>The unit of the Focus that the lower track (hits) follows. The finest one of the Focus is chosen.</summary>
internal enum TimelineHitsUnitKind
{
    /// <summary>The Focus does not even reach a project (the lower track is empty).</summary>
    None,

    /// <summary>A project (all statements under it).</summary>
    Project,

    /// <summary>A file (all statements under it).</summary>
    File,

    /// <summary>A method (all statements under it).</summary>
    Method,

    /// <summary>The one selected statement.</summary>
    Statement,
}

/// <summary>The unit for judging the hits of the lower track (the kind + the set of statements belonging to it).</summary>
/// <remarks>
/// The judgment runs per tick, so the set of statements is folded into a bit sequence and compared with the Activity Diff by a word-wise AND
/// (even with thousands of statements in a file, the cost per tick is proportional only to the length of the bit sequence). Rebuilt only when the Focus changes.
/// </remarks>
internal sealed record TimelineHitsUnit
{
    /// <summary>The unit with nothing to draw in the lower track.</summary>
    public static readonly TimelineHitsUnit None = new(TimelineHitsUnitKind.None, []);

    /// <summary>All statements of the project. Judged by whether any statement was executed in the tick, without building a set.</summary>
    public static readonly TimelineHitsUnit Project = new(TimelineHitsUnitKind.Project, []);

    private readonly int[] _bits;

    public TimelineHitsUnit(TimelineHitsUnitKind kind, ReadOnlySpan<int> statementIds)
    {
        Kind = kind;
        var maxId = -1;
        foreach (var statementId in statementIds)
        {
            maxId = Math.Max(maxId, statementId);
        }

        _bits = StatementFlagBuffer.EncodeSetBits(statementIds, maxId + 1);
    }

    public TimelineHitsUnitKind Kind { get; }

    // The same unit if the set of statements is the same (compared by the bit sequence, not by the array reference).
    public bool Equals(TimelineHitsUnit? other) =>
        other is not null && Kind == other.Kind && _bits.AsSpan().SequenceEqual(other._bits);

    public override int GetHashCode() => HashCode.Combine(Kind, _bits.Length);

    /// <summary>Whether any statement of this unit was executed in the tick. Layer 1 is lossless, so the bits alone determine it.</summary>
    public bool IsHit(ActivityDiff diff)
    {
        var words = diff.ExecutedBitWords;
        if (Kind == TimelineHitsUnitKind.Project)
        {
            for (var i = 0; i < words.Count; i++)
            {
                if (words[i] != 0)
                {
                    return true;
                }
            }

            return false;
        }

        var length = Math.Min(_bits.Length, words.Count);
        for (var i = 0; i < length; i++)
        {
            if ((_bits[i] & words[i]) != 0)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>The sequence of samples in which the visible range is folded into columns (1 column = <c>ticksPerColumn</c> ticks).</summary>
/// <param name="Samples">The value per column (index = the column number from the head of the visible range).</param>
/// <param name="Max">The maximum of the samples (the vertical scale of the drawing. 0 means there is nothing to draw).</param>
internal sealed record TimelineTrack(TimelineTrackKind Kind, IReadOnlyList<int> Samples, int Max)
{
    // The same track if the contents of the columns are the same. The pane uses this to skip re-rendering.
    public bool Equals(TimelineTrack? other) =>
        other is not null && Kind == other.Kind && Max == other.Max && Samples.SequenceEqual(other.Samples);

    public override int GetHashCode() => HashCode.Combine(Kind, Max, Samples.Count);
}

/// <summary>One mark. Only <see cref="TimelineMarkerKind.Loss"/> has a range; for the others <paramref name="ToTickSeq"/> is null.</summary>
internal readonly record struct TimelineMarker(TimelineMarkerKind Kind, ulong TickSeq, ulong? ToTickSeq);

/// <summary>One boundary at the head of the window.</summary>
internal readonly record struct TimelineBoundary(TimelineBoundaryKind Kind, ulong TickSeq);

/// <summary>The display content of the Timeline. Only the visible range <paramref name="From"/> to <paramref name="To"/> is drawn, not the whole window.</summary>
/// <param name="TicksPerColumn">The number of ticks per column (fixed scale).</param>
/// <param name="CursorTick">The tick being drawn (the latest in LIVE, the tick of the Focus in Recording). It may be outside the visible range.</param>
/// <param name="RulerTicks">The ticks where the ruler labels are placed (within the visible range. Round values at which the label spacing is readable).</param>
internal sealed record TimelineView(
    ulong From,
    ulong To,
    int TicksPerColumn,
    ulong CursorTick,
    TimelineHitsUnitKind HitsUnit,
    TimelineTrack Activity,
    TimelineTrack Hits,
    IReadOnlyList<ulong> RulerTicks,
    IReadOnlyList<TimelineMarker> Markers,
    IReadOnlyList<TimelineBoundary> Boundaries)
{
    // Not redrawn if equal as a value (in LIVE it is rebuilt every tick, so compare down to the columns to narrow down).
    public bool Equals(TimelineView? other) =>
        other is not null
        && From == other.From && To == other.To && TicksPerColumn == other.TicksPerColumn
        && CursorTick == other.CursorTick && HitsUnit == other.HitsUnit
        && Activity.Equals(other.Activity) && Hits.Equals(other.Hits)
        && RulerTicks.SequenceEqual(other.RulerTicks)
        && Markers.SequenceEqual(other.Markers) && Boundaries.SequenceEqual(other.Boundaries);

    public override int GetHashCode() => HashCode.Combine(From, To, TicksPerColumn, CursorTick, HitsUnit, Activity, Markers.Count, Boundaries.Count);
}

/// <summary>The mapping from the window of the Flight Recorder (the Layer 1 Activity Diff sequences and the Layer 2 record sequences of all projects of the run) + Focus → the Timeline. Pure functions.</summary>
/// <remarks>
/// The scale is fixed (1 column = <c>ticksPerColumn</c> ticks × <see cref="ColumnPx"/> px), so it is enough to fold only the visible range,
/// and the cost is proportional to the width of the screen, not to the length of the window. There is no branch between LIVE and Recording.
/// </remarks>
internal static class TimelineProjection
{
    /// <summary>The column width (px). It is the scale of the fixed scale itself; drawing, clicks, and the ruler spacing are determined by this value.</summary>
    public const int ColumnPx = 4;

    /// <summary>The nominal length of a tick (ms). Not real time but a guide for reading the ruler.</summary>
    public const int MillisecondsPerTick = 100;

    /// <summary>The minimum spacing at which ruler labels do not overlap (px).</summary>
    private const int RulerLabelMinPx = 80;

    /// <summary>The candidates for the ruler spacing (ticks). 1 s / 5 s / 10 s / 30 s / 1 min / 5 min / 10 min / 30 min / 1 h.</summary>
    private static readonly ulong[] RulerSteps = [10, 50, 100, 300, 600, 3_000, 6_000, 18_000, 36_000];

    /// <summary>The limit on the number of columns on the horizontal axis. The number at which the width (columns × <see cref="ColumnPx"/>) fits within the browser's limit on element width.</summary>
    /// <remarks>Tick numbers are values carried by the debuggee and Recordings, so the width is never used directly as the number of columns (a huge number would overflow <c>int</c>).</remarks>
    public const int MaxColumns = 4_000_000;

    /// <summary>The number of columns covering the tick range (the last column counts as one even if partial). Never exceeds <see cref="MaxColumns"/>.</summary>
    public static int ColumnCount(ulong from, ulong to, int ticksPerColumn) =>
        to < from ? 0 : (int)Math.Min((to - from) / (ulong)ticksPerColumn, MaxColumns - 1) + 1;

    /// <summary>The window used for the horizontal axis. For a window whose number of columns exceeds <see cref="MaxColumns"/>, only the newest <see cref="MaxColumns"/> columns are kept (the head is advanced).</summary>
    public static (ulong From, ulong To) ClampWindow(ulong from, ulong to, int ticksPerColumn)
    {
        var span = (ulong)(MaxColumns - 1) * (ulong)ticksPerColumn;
        return to >= from && to - from > span ? (to - span, to) : (from, to);
    }

    /// <summary>The column number counted from the head of the visible range. Outside the range, clamped to the end column.</summary>
    public static int ColumnOf(ulong tickSeq, ulong from, ulong to, int ticksPerColumn)
    {
        if (tickSeq <= from)
        {
            return 0;
        }

        var column = (Math.Min(tickSeq, to) - from) / (ulong)ticksPerColumn;
        return (int)Math.Min(column, (ulong)Math.Max(ColumnCount(from, to, ticksPerColumn) - 1, 0));
    }

    /// <summary>The first tick of the column (the mapping from click → tick).</summary>
    public static ulong TickOfColumn(int column, ulong from, int ticksPerColumn) =>
        from + (ulong)Math.Max(column, 0) * (ulong)ticksPerColumn;

    /// <summary>The nominal elapsed time of a tick (not real time but number of ticks × 100 ms).</summary>
    /// <remarks>A huge tick number is clamped to the limit of <see cref="TimeSpan"/> (it is a value for reading the ruler, so an overflow must not stop the drawing).</remarks>
    public static TimeSpan Elapsed(ulong tickSeq) =>
        tickSeq > (ulong)(TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerMillisecond / MillisecondsPerTick)
            ? TimeSpan.MaxValue
            : TimeSpan.FromMilliseconds(tickSeq * (double)MillisecondsPerTick);

    /// <param name="activities">The Layer 1 histories of all projects of the run (upper track = the sum of the number of executed statements, boundary).</param>
    /// <param name="focusedActivity">The Layer 1 history of the project of the Focus (hits of the lower track). Null if the Focus does not reach a project.</param>
    /// <param name="traces">The Layer 2 histories of all projects of the run (marks, boundary).</param>
    /// <param name="hitsUnit">The unit of the hits of the lower track (the finest one of the Focus). The pane makes it from the Focus and rebuilds it only when the Focus changes.</param>
    /// <param name="isRunEnded">Whether there is a fact that the run has ended ("treated as ended" for a run of a Recording is not a fact, so false).</param>
    /// <param name="recordings">The copy of the Recording list (those containing this run become Freeze marks. Freezes by the UI and by AI are seen through the same entry point).</param>
    /// <param name="from">The first tick of the visible range (including overscan).</param>
    /// <param name="to">The last tick of the visible range (including overscan).</param>
    public static TimelineView Build(
        IReadOnlyList<ActivityTickHistory> activities,
        ActivityTickHistory? focusedActivity,
        IReadOnlyList<TraceTickHistory> traces,
        RunState run,
        TimelineHitsUnit hitsUnit,
        IReadOnlyList<RecordingSummary> recordings,
        bool isRunEnded,
        ulong from,
        ulong to,
        int ticksPerColumn)
    {
        var columns = ColumnCount(from, to, ticksPerColumn);
        var activitySamples = new int[columns];
        var hitSamples = new int[columns];
        var activityMax = 0;
        var hitsMax = 0;

        // The upper track is the maximum within the column of the per-tick sums. With one project, the diff itself is the value of the tick, so no storage for the sums is made.
        var tickSums = activities.Count > 1 && to >= from && to - from < int.MaxValue ? new int[(int)(to - from) + 1] : null;
        foreach (var activity in activities)
        {
            foreach (var diff in activity.Diffs)
            {
                if (diff.TickSeq < from || diff.TickSeq > to)
                {
                    continue;
                }

                var size = SizeOf(diff);
                if (tickSums is not null)
                {
                    size = tickSums[(int)(diff.TickSeq - from)] += size;
                }

                var column = ColumnOf(diff.TickSeq, from, to, ticksPerColumn);
                if (size > activitySamples[column])
                {
                    activitySamples[column] = size;
                }

                activityMax = Math.Max(activityMax, size);
            }
        }

        if (focusedActivity is not null && hitsUnit.Kind != TimelineHitsUnitKind.None)
        {
            foreach (var diff in focusedActivity.Diffs)
            {
                if (diff.TickSeq >= from && diff.TickSeq <= to && hitsUnit.IsHit(diff))
                {
                    hitSamples[ColumnOf(diff.TickSeq, from, to, ticksPerColumn)] = 1;
                    hitsMax = 1;
                }
            }
        }

        return new TimelineView(
            from,
            to,
            ticksPerColumn,
            run.TickSeq,
            hitsUnit.Kind,
            new TimelineTrack(TimelineTrackKind.Activity, activitySamples, activityMax),
            new TimelineTrack(TimelineTrackKind.Hits, hitSamples, hitsMax),
            RulerTicks(from, to, ticksPerColumn),
            Markers(traces, run, recordings, isRunEnded, from, to),
            Boundaries(activities, traces, from, to));
    }

    /// <summary>The ticks of the ruler. Chooses the smallest round spacing (in seconds or minutes) at which labels do not overlap, and places labels at the ticks that are multiples of it.</summary>
    /// <remarks>Labels are placed at multiples of the absolute tick value, not relative to the visible range, so their positions do not move when scrolling.</remarks>
    private static IReadOnlyList<ulong> RulerTicks(ulong from, ulong to, int ticksPerColumn)
    {
        if (to < from)
        {
            return [];
        }

        var minimum = (ulong)Math.Ceiling((double)RulerLabelMinPx / ColumnPx) * (ulong)ticksPerColumn;
        var step = RulerSteps[^1];
        foreach (var candidate in RulerSteps)
        {
            if (candidate >= minimum)
            {
                step = candidate;
                break;
            }
        }

        // If the tick number is close to the limit of ulong, the addition wraps around and never ends. Check the room left before adding.
        var ticks = new List<ulong>();
        var tick = from / step * step;
        if (tick < from)
        {
            if (tick > ulong.MaxValue - step)
            {
                return ticks;
            }

            tick += step;
        }

        while (tick <= to)
        {
            ticks.Add(tick);
            if (tick > ulong.MaxValue - step)
            {
                break;
            }

            tick += step;
        }

        return ticks;
    }

    /// <summary>The number of statements hit in the tick (the popcount of the bit sequence). Scans the ticks of the visible range × a bit sequence of the full length of the Map, so this dominates the time of the projection.</summary>
    private static int SizeOf(ActivityDiff diff)
    {
        var words = diff.ExecutedBitWords;
        var size = 0;
        for (var i = 0; i < words.Count; i++)
        {
            size += BitOperations.PopCount((uint)words[i]);
        }

        return size;
    }

    private static IReadOnlyList<TimelineMarker> Markers(
        IReadOnlyList<TraceTickHistory> traces,
        RunState run,
        IReadOnlyList<RecordingSummary> recordings,
        bool isRunEnded,
        ulong from,
        ulong to)
    {
        var markers = new List<TimelineMarker>();
        if (from <= 1 && to >= 1)
        {
            markers.Add(new TimelineMarker(TimelineMarkerKind.RunStart, 1, null));
        }

        if (isRunEnded && run.TickSeq >= from && run.TickSeq <= to)
        {
            markers.Add(new TimelineMarker(TimelineMarkerKind.RunEnd, run.TickSeq, null));
        }

        foreach (var recording in recordings)
        {
            if (FreezeTickOf(recording, run.RunId) is { } frozenAt && frozenAt >= from && frozenAt <= to)
            {
                markers.Add(new TimelineMarker(TimelineMarkerKind.Freeze, frozenAt, null));
            }
        }

        foreach (var trace in traces)
        {
            AddTraceMarkers(markers, trace, from, to);
        }

        return markers;
    }

    // Marks of the same kind in the same tick are one, even across projects (there is no resolution finer than a column).
    private static void AddTraceMarkers(List<TimelineMarker> markers, TraceTickHistory trace, ulong from, ulong to)
    {
        foreach (var record in trace.Records)
        {
            if (record.TickSeq < from || record.TickSeq > to)
            {
                continue;
            }

            // No matter how many there are in the same tick, there is one mark (there is no resolution finer than a column).
            var started = false;
            var ended = false;
            foreach (var traceEvent in record.Events)
            {
                started |= traceEvent is WaitStartEntry;
                ended |= traceEvent is WaitEndEntry;
            }

            if (started)
            {
                AddOnce(markers, new TimelineMarker(TimelineMarkerKind.WaitStart, record.TickSeq, null));
            }

            if (ended)
            {
                AddOnce(markers, new TimelineMarker(TimelineMarkerKind.WaitEnd, record.TickSeq, null));
            }

            if (record.CurrentSet is not null)
            {
                AddOnce(markers, new TimelineMarker(TimelineMarkerKind.SetSwitch, record.TickSeq, null));
            }

            foreach (var loss in record.Losses)
            {
                if (loss.ToTickSeq >= from && loss.FromTickSeq <= to)
                {
                    AddOnce(markers, new TimelineMarker(TimelineMarkerKind.Loss, loss.FromTickSeq, loss.ToTickSeq));
                }
            }
        }
    }

    private static void AddOnce(List<TimelineMarker> markers, TimelineMarker marker)
    {
        if (!markers.Contains(marker))
        {
            markers.Add(marker);
        }
    }

    /// <summary>Shows only the boundaries within the visible range (a boundary that coincides with the head of the window is the "left edge of the window" itself, so marking it is meaningless).</summary>
    /// <remarks>The head may differ per project, so the newest one is the boundary (before it, some project is missing).</remarks>
    private static IReadOnlyList<TimelineBoundary> Boundaries(IReadOnlyList<ActivityTickHistory> activities, IReadOnlyList<TraceTickHistory> traces, ulong from, ulong to)
    {
        var boundaries = new List<TimelineBoundary>(2);
        if (RetainedFrom(activities) is { } activityFrom && activityFrom > from && activityFrom <= to)
        {
            boundaries.Add(new TimelineBoundary(TimelineBoundaryKind.Activity, activityFrom));
        }

        ulong? traceFrom = null;
        foreach (var trace in traces)
        {
            traceFrom = traceFrom is { } current ? Math.Max(current, trace.RetainedFromTickSeq) : trace.RetainedFromTickSeq;
        }

        if (traceFrom is { } retained && retained > from && retained <= to)
        {
            boundaries.Add(new TimelineBoundary(TimelineBoundaryKind.Trace, retained));
        }

        return boundaries;
    }

    /// <summary>The head of the range in which the run's Layer 1 remains (the newest of the heads per project). Null if there is no history.</summary>
    public static ulong? RetainedFrom(IReadOnlyList<ActivityTickHistory> activities)
    {
        ulong? retainedFrom = null;
        foreach (var activity in activities)
        {
            retainedFrom = retainedFrom is { } current ? Math.Max(current, activity.RetainedFromTickSeq) : activity.RetainedFromTickSeq;
        }

        return retainedFrom;
    }

    /// <summary>The last tick at which the Recording cut out this run (the maximum of the projects under it). Null if it does not contain this run.</summary>
    private static ulong? FreezeTickOf(RecordingSummary recording, Guid runId)
    {
        ulong? frozenAt = null;
        foreach (var run in recording.Runs)
        {
            if (run.RunId != runId)
            {
                continue;
            }

            foreach (var project in run.Projects)
            {
                frozenAt = frozenAt is { } current ? Math.Max(current, project.ToTickSeq) : project.ToTickSeq;
            }
        }

        return frozenAt;
    }
}
