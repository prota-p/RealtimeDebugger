namespace RealtimeDebugger.UI.State.Observation;

/// <summary>Response to a request to open a Recording (material for the notice bar local to the pane; not a fact, so it does not stay in the store).</summary>
internal enum RecordingOpenResult
{
    /// <summary>Opened (including when it was already open).</summary>
    Opened,

    /// <summary>Absent or unreadable.</summary>
    Unavailable,

    /// <summary>Cannot be opened because the number loaded has reached the limit (<see cref="IObservationState.OpenedRecordingUsage"/>).</summary>
    LimitReached,
}
