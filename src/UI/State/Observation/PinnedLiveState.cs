using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>Result of the entry that places a snapshot as of tick T (<see cref="IObservationState.Seek"/>).</summary>
internal enum SeekResult
{
    /// <summary>The snapshot was placed as of T.</summary>
    Placed,

    /// <summary>There is no run where the Focus reads (the Recording is not open, there is no run, no project has arrived yet). Not placed.</summary>
    NotAvailable,

    /// <summary>In LIVE, T has left the window of the Flight Recorder. Not placed (the previously placed snapshot was discarded).</summary>
    WindowPassed,

    /// <summary>In LIVE, the run has ended and the window cannot be read. Not placed (the previously placed snapshot was discarded).</summary>
    RunEnded,
}

/// <summary>
/// The snapshot pinned in LIVE (one per Viewpoint; run × tick) and the Read Port of its run family. What panes read when the Focus is Pinned in LIVE (<c>FocusRuns.Of</c>).
/// </summary>
/// <remarks>
/// <para>
/// Only the pinned run is shown replaced with a per-Viewpoint copy that has the same Map (<see cref="RunState.PinnedViewOf"/>). The facts of the copy are replaced with
/// "the Observation Snapshot of tick T" of the Flight Recorder, and the current state that has no position in time (alive or not, the judgments on intent, where the source is) is read from the original. Other runs and history (tick ranges)
/// pass straight through the live Read Port (observation-store.md「Recording の読み取り」).
/// </para>
/// <para>
/// The storage location is the per-Viewpoint store, and the only single writer of the snapshot is that Viewpoint's renderer (the Seek Policy). The observation thread does not touch the copy (it writes only the original).
/// </para>
/// </remarks>
internal sealed class PinnedLiveState : IObservationRuns
{
    private readonly IObservationRuns _live;
    private readonly RunState _origin;
    private readonly RunState _pinned;

    // The list of live runs (an immutable sequence), and the sequence with one of them replaced by the copy. Not rebuilt until the list is replaced.
    private IReadOnlyList<RunState>? _liveRuns;
    private IReadOnlyList<RunState> _runs = [];

    private PinnedLiveState(IObservationRuns live, RunState origin)
    {
        _live = live;
        _origin = origin;
        _pinned = RunState.PinnedViewOf(origin);
    }

    public Guid RunId => _origin.RunId;

    /// <summary>Tick of the last placed snapshot (null if not placed yet).</summary>
    public ulong? TickSeq { get; private set; }

    /// <summary>
    /// Turns the one in the Viewpoint's storage location (<paramref name="current"/>) into the next one, placed as of tick T of the run. If the run changed or the run object was replaced, the copy is rebuilt.
    /// If it cannot be placed, Next is null (the storage location discards the previous one; a copy that could not be placed is never shown to readers).
    /// </summary>
    /// <returns>Changed is whether the contents visible to readers (the copy object, the tick, the number of projects) changed.</returns>
    public static (PinnedLiveState? Next, SeekResult Result, bool Changed) Place(PinnedLiveState? current, IObservationRuns live, Guid runId, ulong tickSeq)
    {
        if (live.FindRun(runId) is not { } origin)
        {
            return (null, SeekResult.NotAvailable, current is not null);
        }

        var next = current is not null && ReferenceEquals(current._origin, origin) ? current : new PinnedLiveState(live, origin);
        var before = (next.TickSeq, next._pinned.Projects.Count);
        var result = next.Seek(tickSeq);
        return result == SeekResult.Placed
            ? (next, result, !ReferenceEquals(next, current) || before != (next.TickSeq, next._pinned.Projects.Count))
            : (null, result, current is not null);
    }

    public IReadOnlyList<RunState> Runs
    {
        get
        {
            var liveRuns = _live.Runs;
            if (!ReferenceEquals(liveRuns, _liveRuns) || liveRuns.Count != _runs.Count)
            {
                _runs = [.. liveRuns.Select(run => run.RunId == RunId ? _pinned : run)];
                _liveRuns = liveRuns;
            }

            return _runs;
        }
    }

    public RunState? FindRun(Guid runId) => runId == RunId ? _pinned : _live.FindRun(runId);

    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => _live.UnreadableProjectsOf(runId);

    public (ulong From, ulong To)? TickRangeOf(Guid runId) => _live.TickRangeOf(runId);

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        _live.CaptureTraceTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds) => _live.CollectExecutionNodes(runId, nodeIds);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        _live.CaptureActivityTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq) =>
        _live.CaptureObservationSnapshot(runId, buildId, tickSeq);

    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => _live.GetScreenshotAt(runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq) =>
        _live.GetScreenshotHistory(runId, fromTickSeq, toTickSeq);

    /// <summary>
    /// Whether the pinned snapshot can still be rebuilt (the run is running and tick T is inside the window). A light query that reads only the start of the window; it may be called on every live tick.
    /// </summary>
    /// <remarks>
    /// The start of the window advances per project, but the Layer 1 rings are bounded by the number of ticks, so they line up. If T is inside the window for even one project, it is treated as readable, and
    /// a project that left the window gets an out-of-range mark when the snapshot is placed.
    /// </remarks>
    public static SeekResult Readability(IObservationRuns live, RunState run, ulong tickSeq)
    {
        if (!run.IsRunning)
        {
            return SeekResult.RunEnded;
        }

        var hasProject = false;
        var hasWindow = false;
        foreach (var project in run.Projects)
        {
            hasProject = true;
            // from = to = 0 reads only the boundary (does not copy Activity Diffs).
            if (live.CaptureActivityTickHistory(run.RunId, project.BuildId, 0, 0) is not { } boundary)
            {
                continue;
            }

            hasWindow = true;
            if (boundary.RetainedFromTickSeq <= tickSeq)
            {
                return SeekResult.Placed;
            }
        }

        // A running run without any window is the gap where the windows were removed before the end notification. Treat it as ended.
        return !hasProject ? SeekResult.NotAvailable : hasWindow ? SeekResult.WindowPassed : SeekResult.RunEnded;
    }

    /// <summary>
    /// How many more ticks of activity enter the window before tick T leaves it (null if T is outside the window, or there is no window, for every project).
    /// </summary>
    /// <remarks>
    /// The window counts only ticks that had activity, so this is "what remains if there is activity every tick" = a lower limit. As in <see cref="Readability"/>,
    /// it is treated as readable if it is inside the window for any one project, and the value of the project that remains longest is returned.
    /// </remarks>
    public static long? ActiveTicksLeft(IObservationRuns live, RunState run, ulong tickSeq)
    {
        long? left = null;
        foreach (var project in run.Projects)
        {
            if (live.CaptureActivityTickHistory(run.RunId, project.BuildId, tickSeq, ulong.MaxValue) is not { } history
                || history.RetainedFromTickSeq > tickSeq)
            {
                continue;
            }

            // When n diffs from T onward remain, the first diff from T onward is evicted when (capacity - n + 1) more have entered.
            var projectLeft = (long)history.WindowCapacity - history.Diffs.Count + 1;
            left = Math.Max(left ?? 0, Math.Max(projectLeft, 0));
        }

        return left;
    }

    /// <summary>Replaces the copy with that as of tick T (all of its projects). Not placed again if it is the same tick and no projects were added.</summary>
    /// <returns>Whether it could be placed. When it cannot (left the window, the run ended, no project), the copy is not changed.</returns>
    private SeekResult Seek(ulong tickSeq)
    {
        var readability = Readability(_live, _origin, tickSeq);
        if (readability != SeekResult.Placed)
        {
            return readability;
        }

        DateTimeOffset? at = null;
        var placed = false;
        foreach (var origin in _origin.Projects)
        {
            var known = _pinned.FindProject(origin.BuildId) is not null;
            if (known && TickSeq == tickSeq)
            {
                continue;
            }

            var project = _pinned.GetOrAddProject(origin.BuildId, () => RunProjectState.PinnedViewOf(origin));
            placed = true;
            if (_live.CaptureObservationSnapshot(RunId, origin.BuildId, tickSeq) is not { } snapshot)
            {
                project.ClearOutsideRecordedRange();
                continue;
            }

            project.ApplySnapshot(snapshot);
            // The authority for the real time of T is the record of T itself (if absent, the time of the previous tick stays).
            at ??= snapshot.Activity?.TickAt ?? snapshot.Trace?.TickAt;
        }

        if (placed)
        {
            // Without a record of T, the time is unknown. If only a project was added to the same T, keep the previous value; otherwise substitute the latest time of the original.
            _pinned.AdvanceTick(tickSeq, at ?? (TickSeq == tickSeq ? _pinned.LastTickAt : _origin.LastTickAt));
        }

        TickSeq = tickSeq;
        return SeekResult.Placed;
    }
}
