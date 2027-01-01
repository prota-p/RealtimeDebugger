using System.Net;

namespace RealtimeDebugger.Observation.Public;

/// <summary>Initialization options of DebuggerHost.</summary>
public sealed class DebuggerHostOptions
{
    public int Port { get; set; } = 5700;

    /// <summary>Addresses of this PC on which the debuggee endpoint (<see cref="Port"/>) also listens. The default is none: loopback only (debuggees on the same PC and the Control API).</summary>
    /// <remarks>
    /// Set only when connecting a debuggee on another machine (such as a Unity Player), to the address that machine reaches (for example the tailnet address).
    /// The unspecified addresses (<c>0.0.0.0</c>, <c>::</c>) are rejected at startup, because they would open the endpoint on every network the PC is on.
    /// Even with the endpoint open, the Control API stays 403 from anything other than loopback.
    /// </remarks>
    public IReadOnlyList<IPAddress> RemoteDebuggeeListenAddresses { get; set; } = [];

    /// <summary>Absolute path of the root of the observed repository (the directory where the `.rtd/` directory exists).</summary>
    /// <remarks>If null, configuration persistence, session output and Recordings are all disabled (the API can be used).</remarks>
    public string? RtdRootPath { get; set; }

    /// <summary>URL of the debugger UI (<c>http://localhost:&lt;ui-port&gt;/</c>). The Control API uses it as the base of the Focus Link that opens a statement.</summary>
    /// <remarks>If null, there is no screen to open (<c>--no-ui</c>), so no Focus Link is returned.</remarks>
    public string? UiUrl { get; set; }

    /// <summary>Debounce width from a configuration change to writing the Configuration Snapshot File. Combines consecutive entry operations into one write. On stop, it flushes without waiting.</summary>
    public TimeSpan ObservationConfigurationWriteDebounce { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Number of ticks covered by one trace-log chunk. Default 600 ticks ≈ 1 minute (at a 100ms tick).</summary>
    public int SessionTraceLogChunkTicks { get; set; } = 600;

    /// <summary>Number of trace-log chunks retained. Beyond it, chunks are deleted from the oldest. Default 10 ≈ 10 minutes (a limit on the amount an AI can read, not a guarantee of how far back it goes).</summary>
    public int SessionTraceLogRetainedChunks { get; set; } = 10;

    /// <summary>Number of Activity Diffs the Flight Recorder ring retains (in ticks). Default 3000 ≈ 5 minutes (at a 100ms tick).</summary>
    /// <remarks>A length that allows for "the time from noticing to Freeze". A tick with zero hits does not consume a slot. 1 or more (0 is rejected at startup). In a project with many statements, if the memory limit is less than even one record, the effective window is 0: records are folded into the Baseline at once and only the boundary advances.</remarks>
    public int FlightRecorderRingTicks { get; set; } = 3000;

    /// <summary>Memory limit of the Flight Recorder ring per project (bytes). The insurance side of the double constraint; when exceeded, the number retained is cut down. Default 64MB.</summary>
    public long FlightRecorderMemoryLimitBytesPerProject { get; set; } = 64L * 1024 * 1024;

    /// <summary>Memory limit per project (bytes) of Layer 2 of the Flight Recorder (Trace Tick Record: TraceHits, WaitPoint events and Observation Loss per tick). Default 64MB.</summary>
    /// <remarks>The tick window is shared with Layer 1 (FlightRecorderRingTicks), and what exceeds this limit is discarded from the oldest (the UI shows "for anything earlier, see the session files"). 0 disables Layer 2 recording.</remarks>
    public long FlightRecorderTraceMemoryLimitBytesPerProject { get; set; } = 64L * 1024 * 1024;

    /// <summary>Limit on the number of nodes held by the Execution Node table per run. Default 1.6 million (about 64MB at 40 bytes each).</summary>
    /// <remarks>An insurance limit. Normally it is not reached, because nodes no longer reachable from hits in the window are discarded over time. What exceeds it is discarded in order of the oldest last arrival and counted as node loss (hits that refer to such a node remain, but their parents can no longer be followed). 0 retains no nodes.</remarks>
    public int ExecutionNodeLimitPerRun { get; set; } = 1_600_000;

    /// <summary>Interval (ticks) at which Checkpoints for seeking (the accumulation of both layers) are placed. Default 300 ≈ 30 seconds (at a 100ms tick). 0 places none (a snapshot is folded from the Baseline every time).</summary>
    /// <remarks>Placed at a fixed interval per run × project and discarded along with the window. The size of one is about number of statements × 16 bytes. The narrower the interval, the faster a backward seek and the more memory used.</remarks>
    public int FlightRecorderCheckpointIntervalTicks { get; set; } = 300;

    /// <summary>Limit on the number of Recordings kept loaded at the same time. Default 4.</summary>
    /// <remarks>Because one uses memory of the same order as the Flight Recorder window (up to 64MB + 64MB per project). What is counted is the number of loaded Recordings; the same Recording opened by multiple readers counts as one. When the limit is reached, no more can be opened (no Notice is issued. The count and the limit are known from <c>DebuggerHost.GetOpenedRecordingUsage</c> and <c>OpenedRecordingUsageChanged</c>).</remarks>
    public int OpenedRecordingLimit { get; set; } = 4;

    /// <summary>How long to keep a run that was disconnected without the end signal, in case it reconnects. Default 1 minute.</summary>
    /// <remarks>If the same run identifies itself again within that time, its records (the windows of both layers, the Latest Recorded Values) continue to be used as is. After that they are released, and a later reconnection starts as a new record.</remarks>
    public TimeSpan DisconnectedRunRetention { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Number of Notices (reports by the debugger about itself) retained. Holds the latest N for the lifetime of the debugger and does not clear them when a run ends. Default 100.</summary>
    /// <remarks>The copy in the UI store has the same limit. It decides how far back a reader can catch up on what it missed with the incremental fetch of `GET /api/notices?after=`.</remarks>
    public int NoticeRetentionCount { get; set; } = 100;

    /// <summary>Disk limit of `Screenshot` per run (bytes). Default 256MB. What exceeds it is discarded from the oldest.</summary>
    /// <remarks>The tick window is shared with Layer 1 (<see cref="FlightRecorderRingTicks"/>), and this is the insurance on the capacity side.</remarks>
    public long ScreenshotStorageLimitBytesPerRun { get; set; } = 256L * 1024 * 1024;
}
