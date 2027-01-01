using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.Eventing;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Observation State Store (the actual object behind <see cref="IObservationState"/>, the only entry panes see). One per Viewpoint (circuit).
/// Reads common to everyone (live runs, configuration, Notices, the Recording list) are delegated to the shared part (<see cref="ISharedObservationState"/>; one per process), and
/// it holds the Viewpoint's copies itself (one set of snapshots of the Opened Recording with its lease, and one snapshot pinned in LIVE). Changes of both flow through the single <see cref="Changed"/>.
/// </summary>
/// <remarks>
/// <para>
/// The store is logically one; that it is split into a shared part and a Viewpoint part, and that loading is shared by leases, is internal to the store. Panes and the Focus do not know it.
/// Only "copies that follow the Focus and can be rebuilt from Observation as long as there is a lease" may be placed in the Viewpoint part (item 1 of ui-internals.md「設計原則（骨格）」).
/// </para>
/// <para>
/// The only writer of the Viewpoint's copies is this Viewpoint's renderer (opening, closing, and seeking come from user operations or the Seek Policy). The observation thread does not touch them.
/// At the end of the scope (after the retention period following disconnection), DI calls <see cref="Dispose"/>, and the lease is returned.
/// </para>
/// </remarks>
internal sealed class ObservationStateStore : IObservationState, IDisposable
{
    private readonly ISharedObservationState _shared;
    private readonly ILogger<ObservationStateStore> _log;
    private OpenedRecordingState? _openedRecording;
    private PinnedLiveState? _pinnedLive;

    public ObservationStateStore(ISharedObservationState shared, ILogger<ObservationStateStore> logger)
    {
        _shared = shared;
        _log = logger;
        _shared.Changed += OnSharedChanged;
    }

    public event Action<ObservationChange>? Changed;

    // ---- Reads common to everyone (delegation) ----

    public IReadOnlyList<RunState> Runs => _shared.Runs;

    public RunState? FindRun(Guid runId) => _shared.FindRun(runId);

    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => _shared.UnreadableProjectsOf(runId);

    public (ulong From, ulong To)? TickRangeOf(Guid runId) => _shared.TickRangeOf(runId);

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        _shared.CaptureTraceTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds) => _shared.CollectExecutionNodes(runId, nodeIds);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        _shared.CaptureActivityTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq) =>
        _shared.CaptureObservationSnapshot(runId, buildId, tickSeq);

    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => _shared.GetScreenshotAt(runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq) =>
        _shared.GetScreenshotHistory(runId, fromTickSeq, toTickSeq);

    public ObservationConfigurationState ObservationConfiguration => _shared.ObservationConfiguration;

    public IReadOnlyList<Notice> Notices => _shared.Notices;

    public FlightRecorderRetention FlightRecorderRetention => _shared.FlightRecorderRetention;

    public RtdRootState RtdRoot => _shared.RtdRoot;

    public IReadOnlyList<RecordingSummary> Recordings => _shared.Recordings;

    public IReadOnlyList<UnreadableRecording> UnreadableRecordings => _shared.UnreadableRecordings;

    public OpenedRecordingUsage OpenedRecordingUsage => _shared.OpenedRecordingUsage;

    public ScreenshotCaptureAvailability ScreenshotCaptureAvailability => _shared.ScreenshotCaptureAvailability;

    public Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default) => _shared.DeleteRecordingAsync(recordingId, cancellationToken);

    public Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default) => _shared.GetRecordingPreviewAsync(recordingId, cancellationToken);

    public Task RefreshRecordingsAsync(CancellationToken cancellationToken = default) => _shared.RefreshRecordingsAsync(cancellationToken);

    public bool RecordingsRefreshFailed => _shared.RecordingsRefreshFailed;

    public bool HasListedRecordings => _shared.HasListedRecordings;

    // ---- The Viewpoint's copies ----

    public OpenedRecordingState? OpenedRecording => _openedRecording;

    /// <remarks>
    /// Does nothing if it is already open. If another Recording is open, that one is let go (its lease is returned). The shared part places the snapshots as of the end before returning them.
    /// The reason it could not be opened is read as "limit" if the state of the number (the lamp) is at the limit, and otherwise as "absent or unreadable".
    /// </remarks>
    public async Task<RecordingOpenResult> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        if (_openedRecording?.RecordingId == recordingId)
        {
            return RecordingOpenResult.Opened;
        }

        var opened = await _shared.OpenRecordingAsync(recordingId, cancellationToken).ConfigureAwait(true);
        if (opened is null)
        {
            return _shared.OpenedRecordingUsage.IsFull ? RecordingOpenResult.LimitReached : RecordingOpenResult.Unavailable;
        }

        var previous = Replace(opened);
        if (previous is not null)
        {
            Notify(ObservationChangeKind.RecordingClosed, previous.RecordingId);
        }

        Notify(ObservationChangeKind.RecordingOpened, recordingId);
        return RecordingOpenResult.Opened;
    }

    public void CloseRecording(string recordingId)
    {
        if (_openedRecording?.RecordingId != recordingId)
        {
            return;
        }

        Replace(null);
        Notify(ObservationChangeKind.RecordingClosed, recordingId);
    }

    public PinnedLiveState? PinnedLive => _pinnedLive;

    public SeekResult Seek(string? recordingId, Guid runId, ulong tickSeq)
    {
        if (recordingId is null)
        {
            return SeekLive(runId, tickSeq);
        }

        if (_openedRecording is not { } opened || opened.RecordingId != recordingId || !opened.Seek(runId, tickSeq))
        {
            return SeekResult.NotAvailable;
        }

        Notify(ObservationChangeKind.RecordingSeeked, recordingId, runId);
        return SeekResult.Placed;
    }

    public void ReleaseLivePin()
    {
        if (_pinnedLive is not { } pinned)
        {
            return;
        }

        _pinnedLive = null;
        Notify(new ObservationChange(ObservationChangeKind.LivePinReleased, pinned.RunId));
    }

    public void Dispose()
    {
        _shared.Changed -= OnSharedChanged;
        _pinnedLive = null;
        Replace(null);
    }

    /// <summary>Places the snapshot pinned in LIVE as of tick T. If the run changed, or the run object was replaced by re-registration, the copy is rebuilt.</summary>
    private SeekResult SeekLive(Guid runId, ulong tickSeq)
    {
        var (next, result, changed) = PinnedLiveState.Place(_pinnedLive, _shared, runId, tickSeq);
        if (next is null)
        {
            ReleaseLivePin();
            return result;
        }

        _pinnedLive = next;
        if (changed)
        {
            Notify(new ObservationChange(ObservationChangeKind.LivePinned, runId));
        }

        return result;
    }

    /// <summary>Replaces the Viewpoint's copy and lets go of the snapshots held before (the lease is returned).</summary>
    private OpenedRecordingState? Replace(OpenedRecordingState? next)
    {
        var previous = _openedRecording;
        _openedRecording = next;
        previous?.Dispose();
        return previous;
    }

    private void OnSharedChanged(ObservationChange change) => Notify(change);

    private void Notify(ObservationChangeKind kind, string recordingId, Guid runId = default) =>
        Notify(new ObservationChange(kind, runId, RecordingId: recordingId));

    private void Notify(ObservationChange change) =>
        StateChangeNotifier.Notify(
            _log, Changed, change,
            "ObservationStateStore subscriber failed: Kind={Kind}, RunId={RunId}, RecordingId={RecordingId}", change.Kind, change.RunId, change.RecordingId);
}
