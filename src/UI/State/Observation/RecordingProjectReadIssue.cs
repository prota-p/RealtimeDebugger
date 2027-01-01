using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>What could not be read in one project of the Opened Recording (a fact about the contents of the Recording; drawn in the sequence of facts).</summary>
/// <param name="Status">Whether the project was read (the reason if not).</param>
/// <param name="MapState">State of the bundled Map (if absent or corrupted, the record can be read but cannot be drawn on the source).</param>
/// <param name="UnreadableLines">Number of lines that could not be read in the trace-log of a project that was read.</param>
/// <param name="NotFrozen">Why Freeze did not put this project in the Recording (null if it did).</param>
internal sealed record RecordingProjectReadIssue(
    Guid BuildId,
    string ProjectName,
    RecordingProjectReadStatus Status,
    RecordingMapState MapState,
    int UnreadableLines,
    RecordingNotFrozenReason? NotFrozen = null)
{
    /// <summary>No snapshot of the project can be built (not put in, not read, no Map). Becomes the "unreadable" mark in Explorer.</summary>
    public bool IsUnreadable => NotFrozen is not null || Status != RecordingProjectReadStatus.Restored || MapState != RecordingMapState.Bundled;
}
