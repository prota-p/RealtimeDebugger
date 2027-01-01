namespace RealtimeDebugger.UI.State.Observation;

/// <summary>What happened in the Observation State Store.</summary>
internal enum ObservationChangeKind
{
    /// <summary>A run was registered (connected, reconnected), and its Run Summary and projects were taken in.</summary>
    RunRegistered,

    RunTerminated,

    /// <summary>A tick of a run arrived, and the last hits of its projects were updated.</summary>
    Tick,

    /// <summary>A Binding Report of configuration arrived and was applied to the projects of all runs that have the build. Per build, not per run.</summary>
    BindingReported,

    /// <summary>The state around configuration that does not belong to a run (the current intent, the persistence state) was replaced. Has no RunId / BuildId.</summary>
    ObservationConfigurationChanged,

    /// <summary>Compile feedback of Watch Expressions arrived and was applied to the run × project.</summary>
    CompilationFeedbackReceived,

    /// <summary>`Screenshot Coverage` (capture state of run × project × entry) changed. Has a RunId (the decision follows the process, not the BuildId).</summary>
    ScreenshotCoverageChanged,

    /// <summary>One Notice (report by the debugger itself) arrived, and the copied sequence was replaced. The sequence does not belong to a run, so there is no RunId / BuildId.</summary>
    NoticeReported,

    /// <summary>The number of loaded Recordings (state of the whole debugger) changed. Has no RunId / BuildId.</summary>
    OpenedRecordingUsageChanged,

    /// <summary>The list of Recordings (copy of the index) was replaced.</summary>
    RecordingsListed,

    /// <summary>A Recording was opened, and its snapshots (as of the end of the record) can be read. Has a RecordingId.</summary>
    RecordingOpened,

    /// <summary>A Recording was closed, and its snapshots can no longer be read. Has a RecordingId.</summary>
    RecordingClosed,

    /// <summary>The snapshot of a run of the Opened Recording was replaced with that as of tick T. Has a RecordingId and a RunId.</summary>
    RecordingSeeked,

    /// <summary>The snapshot pinned in LIVE was placed as of tick T. Has a RunId.</summary>
    LivePinned,

    /// <summary>The snapshot pinned in LIVE was let go (returned to Latest, where the Focus reads changed). Has a RunId.</summary>
    LivePinReleased,
}

/// <summary>
/// "What changed", carried by change notifications of the store. A vocabulary for differences that cannot be known just by reading the snapshot (the current facts),
/// and the place for new kinds as they are added (held / binding). Panes do not make decisions on the observation thread with this (decisions are made on the renderer by reading the store and the Focus).
/// </summary>
/// <remarks>Never finer than per run. One tick carries all projects of the run, so splitting per project only increases the number of notifications.
/// A binding is per build and spans multiple runs, so it has no RunId and carries a BuildId. The snapshot of intent does not belong to a run, so it has neither.
/// The Recording family carries a RecordingId (the Opened Recording is looked up by id).</remarks>
internal sealed record ObservationChange(ObservationChangeKind Kind, Guid RunId, Guid BuildId = default, string? RecordingId = null);
