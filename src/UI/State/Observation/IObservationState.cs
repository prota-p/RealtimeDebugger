using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Read Port of the Observation State Store. Beside the run family (<see cref="IObservationRuns"/> = the list and lookup of live runs and queries to the window of the Flight Recorder) are
/// what surrounds configuration and does not belong to a run (<see cref="ObservationConfiguration"/>), the copy of Notices (<see cref="Notices"/>), and Recordings (the copy of the list, and the snapshots of the Opened Recording).
/// </summary>
/// <remarks>
/// The store is logically one, and this is all that panes see. The actual object is <see cref="ObservationStateStore"/> (per Viewpoint; holds the Viewpoint's copy = the snapshots of the Opened Recording, and
/// delegates reads common to everyone to <see cref="SharedObservationState"/>). The split is internal to the store. Things that read the store and change the Focus, such as
/// the Focus rules (Policy), depend only on this Read Port, keeping the rules unit-testable without DI and DebuggerHost.
/// Panes also inject this Read Port. Only the one line of <c>FocusRuns.Of</c> chooses the run family to read (live or the Opened Recording) by the mode of the Focus.
/// </remarks>
internal interface IObservationState : IObservationRuns
{
    /// <summary>Raised when facts change. The raiser is the observation thread (the renderer's thread for the Recording family).</summary>
    event Action<ObservationChange>? Changed;

    /// <summary>Debugger state around configuration that does not belong to a run (the current intent and the persistence state). Replacement of an immutable value.</summary>
    ObservationConfigurationState ObservationConfiguration { get; }

    /// <summary>Copy of the Notices (reports by the debugger itself). An immutable sequence in ascending order of Sequence; the oldest drop first at the same limit as Observation.</summary>
    IReadOnlyList<Notice> Notices { get; }

    /// <summary>Retention window of the Flight Recorder (the number used in the guidance "for anything earlier, see the session files").</summary>
    FlightRecorderRetention FlightRecorderRetention { get; }

    /// <summary>Whether there is an output destination (`.rtd/`). One state that disables persistence, Freeze, and the Recording list at the same time; it does not change after startup.</summary>
    RtdRootState RtdRoot { get; }

    /// <summary>List of Recordings (copy of the index; replaced by <see cref="RefreshRecordingsAsync"/>). Empty if there is no output destination.</summary>
    IReadOnlyList<RecordingSummary> Recordings { get; }

    /// <summary>Recordings whose index cannot be read (name and reason; a lamp).</summary>
    IReadOnlyList<UnreadableRecording> UnreadableRecordings { get; }

    /// <summary>Snapshots of the Recording this Viewpoint has open (at most one; null if none is open).</summary>
    OpenedRecordingState? OpenedRecording { get; }

    /// <summary>Number of loaded Recordings and the limit (state of the whole debugger; no new Recording can be opened while the limit is reached).</summary>
    OpenedRecordingUsage OpenedRecordingUsage { get; }

    /// <summary>Whether this debugger can capture the screen (state of the whole debugger; a lamp). If it cannot, capture does not start even with a `Screenshot` intent.</summary>
    ScreenshotCaptureAvailability ScreenshotCaptureAvailability { get; }

    /// <summary>Whether the list has been read at least once (until then, an empty list means "not read yet", not "none").</summary>
    bool HasListedRecordings { get; }

    /// <summary>
    /// Reads the list again (on opening the Recordings list and its refresh button: this also picks up folders changed outside the debugger).
    /// A Freeze or a delete through this debugger rereads it without being asked. Among overlapping rereads, the one requested later wins (an overtaken old result is discarded).
    /// A failure is not thrown but recorded in <see cref="RecordingsRefreshFailed"/> and the log (only cancellation throws).
    /// </summary>
    Task RefreshRecordingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes one saved Recording (cannot be undone). A delete that succeeds is followed by a reread of the list, in every window.</summary>
    Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default);

    /// <summary>The first and the last `Screenshot` of a saved Recording, small (for a row of the Recordings list). Read from the files each time, without opening the Recording. null if it carries no image or cannot be read.</summary>
    Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default);

    /// <summary>The last requested reread of the list failed (<see cref="Recordings"/> may be old; a lamp; false once the next reread succeeds).</summary>
    bool RecordingsRefreshFailed { get; }

    /// <summary>Opens a Recording and places the snapshots as of the end of the record. The one this Viewpoint had open before is let go. The reason it cannot be opened (absent or unreadable / limit) is returned in the response (local to the pane).</summary>
    Task<RecordingOpenResult> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default);

    /// <summary>Closes the Opened Recording (does nothing if it is not open).</summary>
    void CloseRecording(string recordingId);

    /// <summary>The snapshot this Viewpoint pinned in LIVE (at most one; null if not pinned).</summary>
    PinnedLiveState? PinnedLive { get; }

    /// <summary>
    /// Places the snapshot of a run as of tick T (only the Seek Policy calls this). One entry regardless of where the Focus reads: if <paramref name="recordingId"/> is null,
    /// replaces the snapshot pinned in LIVE; otherwise the snapshot of that Opened Recording. When it cannot be placed in LIVE (left the window, the run ended), the previously placed snapshot is discarded.
    /// </summary>
    SeekResult Seek(string? recordingId, Guid runId, ulong tickSeq);

    /// <summary>Discards the snapshot pinned in LIVE (returned to Latest, where the Focus reads or the run changed; called by the Seek Policy). Does nothing if there is none.</summary>
    void ReleaseLivePin();
}
