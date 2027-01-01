using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Snapshots of the Opened Recording (a <see cref="RunState"/> per run; the same type as live) and the Read Port to the history of that Recording.
/// Placed in <see cref="IObservationState.OpenedRecording"/> of the store, it is what panes read when the mode of the Focus is Recording.
/// </summary>
/// <remarks>
/// <para>
/// The storage location is the per-Viewpoint (circuit) store (<see cref="ObservationStateStore"/>), and the only single writer of the snapshots is that Viewpoint's renderer (the snapshot of the end when opening, and the Seek Policy).
/// The observation thread does not touch them. This is a separate family from the live snapshots (writer = the observation thread), so "the basis for having no lock = a single writer" holds for both families.
/// </para>
/// <para>
/// Replacing a snapshot is a pure function of (recording, run, T) (<c>CaptureObservationSnapshot</c> → <c>RunProjectState.ApplySnapshot</c>), and the source is one, in Observation.
/// Loading in Observation is shared by leases, and discarding these snapshots (<see cref="Dispose"/>) returns the lease.
/// </para>
/// </remarks>
internal sealed class OpenedRecordingState : IObservationRuns, IDisposable
{
    private readonly IReadOnlyDictionary<Guid, RunState> _runs;
    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<RecordingProjectSummary>> _unreadableProjects;
    private readonly IRecordingHistorySource _source;
    private readonly IDisposable? _lease;

    // Tick of the last placed snapshot per run. To avoid repeating a replacement for the same tick (the end right after opening and the first run of the Seek Policy overlap).
    private readonly Dictionary<Guid, ulong> _appliedTickByRun = [];

    /// <param name="lease">The lease from Observation. Product code must always pass it (tests pair with a stand-in for the history source, so it may be absent).</param>
    public OpenedRecordingState(
        RecordingSummary summary,
        IReadOnlyList<RunState> runs,
        IReadOnlyDictionary<Guid, IReadOnlyList<RecordingProjectSummary>> unreadableProjects,
        IRecordingHistorySource source,
        IDisposable? lease = null)
    {
        Summary = summary;
        Runs = runs;
        _runs = runs.ToDictionary(run => run.RunId);
        _unreadableProjects = unreadableProjects;
        _source = source;
        _lease = lease;
    }

    /// <summary>Returns the lease (Observation releases the loaded Recording when the last lease is returned).</summary>
    public void Dispose() => _lease?.Dispose();

    public string RecordingId => Summary.RecordingId;

    /// <summary>Copy of the index (recording-info.json). The date and time, the note, the tick range per run, and whether there is a Build Snapshot.</summary>
    public RecordingSummary Summary { get; }

    /// <summary>Runs whose snapshots have only the projects whose bundled Map could be read (in the order of the index).</summary>
    public IReadOnlyList<RunState> Runs { get; }

    public RunState? FindRun(Guid runId) => _runs.GetValueOrDefault(runId);

    /// <summary>Projects for which no snapshot could be built (no bundled Map, restoration skipped). Material for the marks in Explorer and the notice bar of Code.</summary>
    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => _unreadableProjects.GetValueOrDefault(runId) ?? [];

    /// <summary>The recorded range of the run (union of the ranges of its projects). null if there is no run or no project.</summary>
    public (ulong From, ulong To)? TickRangeOf(Guid runId)
    {
        (ulong From, ulong To)? range = null;
        foreach (var run in Summary.Runs)
        {
            if (run.RunId != runId)
            {
                continue;
            }

            foreach (var project in run.Projects)
            {
                range = range is { } current
                    ? (Math.Min(current.From, project.FromTickSeq), Math.Max(current.To, project.ToTickSeq))
                    : (project.FromTickSeq, project.ToTickSeq);
            }
        }

        return range;
    }

    /// <summary>Replaces the display of the run with that as of tick T (all of its projects). Does nothing if it is the same tick.</summary>
    /// <remarks>
    /// If T is outside the recorded range of a project (no snapshot), the values of the previous T are cleared rather than kept, and an out-of-range mark is put on it
    /// (if kept, the values of the previous T would look like those of the current T only in that project).
    /// </remarks>
    /// <returns>Whether the display was set to T (false if there is no run).</returns>
    public bool Seek(Guid runId, ulong tickSeq)
    {
        if (FindRun(runId) is not { } run)
        {
            return false;
        }

        if (_appliedTickByRun.TryGetValue(runId, out var applied) && applied == tickSeq)
        {
            return true;
        }

        DateTimeOffset? at = null;
        foreach (var project in run.Projects)
        {
            var snapshot = _source.CaptureObservationSnapshot(RecordingId, runId, project.BuildId, tickSeq);
            if (snapshot is null)
            {
                project.ClearOutsideRecordedRange();
                continue;
            }

            project.ApplySnapshot(snapshot);
            // The authority for the real time of T is the record of T itself (if absent, the time of the previous tick stays).
            at ??= snapshot.Activity?.TickAt ?? snapshot.Trace?.TickAt;
        }

        _appliedTickByRun[runId] = tickSeq;
        run.AdvanceTick(tickSeq, at ?? run.LastTickAt);
        return true;
    }

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        _source.CaptureTraceTickHistory(RecordingId, runId, buildId, fromTickSeq, toTickSeq);

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds) => _source.CollectExecutionNodes(RecordingId, runId, nodeIds);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        _source.CaptureActivityTickHistory(RecordingId, runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq) =>
        _source.CaptureObservationSnapshot(RecordingId, runId, buildId, tickSeq);

    // `Screenshot` is of the run dimension, so no project is named.
    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => _source.GetScreenshotAt(RecordingId, runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq) =>
        _source.GetScreenshotHistory(RecordingId, runId, fromTickSeq, toTickSeq);
}
