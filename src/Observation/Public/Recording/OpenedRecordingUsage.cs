namespace RealtimeDebugger.Observation.Public.Recording;

/// <summary>The number of loaded Recordings and the limit (<see cref="DebuggerHostOptions.OpenedRecordingLimit"/>).</summary>
/// <remarks>State of the whole debugger. The number counts loaded Recordings; the same Recording opened by multiple readers counts as one. While the limit is reached, no new Recording can be opened.</remarks>
public sealed record OpenedRecordingUsage(int Count, int Limit)
{
    public bool IsFull => Count >= Limit;
}
