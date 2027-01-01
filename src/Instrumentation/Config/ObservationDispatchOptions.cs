namespace RealtimeDebugger.Instrumentation.Config;

internal sealed class ObservationDispatchOptions
{
    public int ExecutionActivityFlushIntervalMs { get; set; } = 100;

    /// <summary>Interval of the housekeeping that cleans up Latest Trace Value Snapshots that are disabled or whose activation epoch does not match (30 seconds by default). Does not depend on the connection state of the channel.</summary>
    public int SnapshotHousekeepingIntervalMs { get; set; } = 30_000;
}
