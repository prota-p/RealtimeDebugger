using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Surface of the shared part of the Observation State Store (one per process). The per-Viewpoint store (<see cref="ObservationStateStore"/>) depends on it,
/// delegates reads common to everyone (live runs, configuration, Notices, the Recording list), and receives snapshots with a lease from the entry that opens a Recording.
/// </summary>
/// <remarks>Panes do not see this surface (panes see only <see cref="IObservationState"/>). Unit tests of the per-Viewpoint store pair it with a stand-in for this surface.</remarks>
internal interface ISharedObservationState : IObservationRuns
{
    /// <summary>Raised when facts change. The raiser is the observation thread.</summary>
    event Action<ObservationChange>? Changed;

    ObservationConfigurationState ObservationConfiguration { get; }

    IReadOnlyList<Notice> Notices { get; }

    FlightRecorderRetention FlightRecorderRetention { get; }

    RtdRootState RtdRoot { get; }

    IReadOnlyList<RecordingSummary> Recordings { get; }

    /// <summary>Recordings whose index cannot be read (name and reason; a lamp).</summary>
    IReadOnlyList<UnreadableRecording> UnreadableRecordings { get; }

    /// <summary>Number of loaded Recordings and the limit (state of the whole debugger; a copy).</summary>
    OpenedRecordingUsage OpenedRecordingUsage { get; }

    /// <summary>Whether this debugger can capture the screen (state of the whole debugger; a copy).</summary>
    ScreenshotCaptureAvailability ScreenshotCaptureAvailability { get; }

    Task RefreshRecordingsAsync(CancellationToken cancellationToken = default);

    Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default);

    Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default);

    bool RecordingsRefreshFailed { get; }

    bool HasListedRecordings { get; }

    /// <summary>Opens a Recording and returns the snapshots as of the end of the record (with a lease). null if absent, unreadable, or at the limit on the number (reported by a Notice).</summary>
    Task<OpenedRecordingState?> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default);
}
