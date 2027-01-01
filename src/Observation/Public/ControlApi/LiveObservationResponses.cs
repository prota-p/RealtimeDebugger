using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/runs/{runId}/projects/{project}/records`. Returns both layers of the Flight Recorder, each in one wrapper with its own retention boundary.</summary>
/// <param name="RunId">Named run. The identity of observation facts is run × <paramref name="BuildId"/>.</param>
/// <param name="BuildId">Build the name resolved to.</param>
/// <param name="ProjectStableKey">Key of that build. null for a project without a key.</param>
/// <param name="Activity">Range read of Layer 1 (which statements ran).</param>
/// <param name="Trace">Range read of Layer 2 (values, WaitPoint, loss). Discarded earlier than Layer 1, so it has its own retention boundary.</param>
[Governance.ExternalShape]
public sealed record LiveRecordsResponse(
    Guid RunId,
    Guid BuildId,
    string? ProjectStableKey,
    LiveActivityRecordsResponse Activity,
    LiveTraceRecordsResponse Trace);

/// <summary>Tick range read of Layer 1. The boundaries tell which part of the requested range is before the retention window and which part of the tail is not observed yet.</summary>
/// <param name="RequestedFromTickSeq">Head of the requested range (both ends inclusive).</param>
/// <param name="RequestedToTickSeq">Tail of the requested range (both ends inclusive).</param>
/// <param name="RetainedFromTickSeq">Records are complete from this tick on. Anything before it is outside the window, not "nothing happened".</param>
/// <param name="LatestObservedTickSeq">Latest observed tick. To decide a range, read only this with <c>from=0&amp;to=0</c>.</param>
/// <param name="IsHeadTruncated">The head of the request is before the retention window, and the first part could not be returned.</param>
/// <param name="IsTailPending">The tail of the request is a tick not observed yet.</param>
/// <param name="Records">Ascending order of tick. A tick absent within the boundaries had no execution.</param>
[Governance.ExternalShape]
public sealed record LiveActivityRecordsResponse(
    ulong RequestedFromTickSeq,
    ulong RequestedToTickSeq,
    ulong RetainedFromTickSeq,
    ulong LatestObservedTickSeq,
    bool IsHeadTruncated,
    bool IsTailPending,
    IReadOnlyList<ActivityRecordResponse> Records);

/// <summary>Tick range read of Layer 2. The retention window, which can be shorter than Layer 1, is expressed by independent boundaries.</summary>
/// <param name="RequestedFromTickSeq">Head of the requested range (both ends inclusive).</param>
/// <param name="RequestedToTickSeq">Tail of the requested range (both ends inclusive).</param>
/// <param name="RetainedFromTickSeq">Records are complete from this tick on. Anything before it is outside the window, not "nothing happened".</param>
/// <param name="LatestObservedTickSeq">Latest observed tick.</param>
/// <param name="IsHeadTruncated">The head of the request is before the retention window, and the first part could not be returned.</param>
/// <param name="IsTailPending">The tail of the request is a tick not observed yet.</param>
/// <param name="Records">Ascending order of tick. A tick absent within the boundaries had no value, WaitPoint or loss facts.</param>
/// <param name="ExecutionNodes">Nodes needed to follow parents all the way from the hits and waits of <paramref name="Records"/> (in order of number = parents first. Includes nodes of other projects). A missing number is a discarded node.</param>
[Governance.ExternalShape]
public sealed record LiveTraceRecordsResponse(
    ulong RequestedFromTickSeq,
    ulong RequestedToTickSeq,
    ulong RetainedFromTickSeq,
    ulong LatestObservedTickSeq,
    bool IsHeadTruncated,
    bool IsTailPending,
    IReadOnlyList<TraceRecordResponse> Records,
    IReadOnlyList<ExecutionNodeEntry> ExecutionNodes);

/// <summary>Layer 1 record of one tick. The bit sequence is indexed by statementId of the Instrumentation Map.</summary>
/// <param name="TickSeq">Number of the tick (increases monotonically within the run).</param>
/// <param name="TickAt">Real time of the tick (the debuggee's clock).</param>
/// <param name="ExecutedBitWords">Bit sequence of the statements executed in this tick. word = statementId / 32, bit = statementId % 32.</param>
[Governance.ExternalShape]
public sealed record ActivityRecordResponse(
    ulong TickSeq,
    DateTimeOffset TickAt,
    IReadOnlyList<int> ExecutedBitWords);

/// <summary>Layer 2 record of one tick. Returns only the recorded content; estimates used to manage the ring are not exposed.</summary>
/// <param name="TickSeq">Number of the tick.</param>
/// <param name="TickAt">Real time of the tick (the debuggee's clock).</param>
/// <param name="Events">Trace events (in order of seq). kind is hit (a Tracepoint hit), waitStart (start of a wait) or waitEnd (end of a wait).</param>
/// <param name="Losses">Windows of discarded observations. For a tick that overlaps a window, read "absent" as "unknown".</param>
/// <param name="Held">Only when the held list changed in this tick, the list after the change (an empty list means "no thread is held"). null if unchanged.</param>
/// <param name="CurrentSet">Only when the current set switched in this tick, the set switched to (the first tick processed after the switch. Its hits may belong to the set before or after). null if not switched.</param>
[Governance.ExternalShape]
public sealed record TraceRecordResponse(
    ulong TickSeq,
    DateTimeOffset TickAt,
    IReadOnlyList<TraceEventEntry> Events,
    IReadOnlyList<ObservationLossEntry> Losses,
    IReadOnlyList<HeldStatement>? Held,
    ObservationSetRef? CurrentSet);

/// <summary>Response of `GET /api/runs/{runId}/projects/{project}/snapshot`. Outside the window, Snapshot is null and the retention boundary shows the reason.</summary>
/// <param name="RunId">Named run.</param>
/// <param name="BuildId">Build the name resolved to.</param>
/// <param name="ProjectStableKey">Key of that build. null for a project without a key.</param>
/// <param name="RequestedTickSeq">Requested tick.</param>
/// <param name="RetainedFromTickSeq">Head of the retention window of Layer 1.</param>
/// <param name="LatestObservedTickSeq">Latest observed tick.</param>
/// <param name="IsBeforeRetainedWindow">The requested tick is before the window of Layer 1 (<paramref name="Snapshot"/> is null).</param>
/// <param name="IsTailPending">The requested tick has not been reached yet (<paramref name="Snapshot"/> is null).</param>
/// <param name="Snapshot">Observation Snapshot of the requested tick. null outside the window.</param>
[Governance.ExternalShape]
public sealed record LiveSnapshotResponse(
    Guid RunId,
    Guid BuildId,
    string? ProjectStableKey,
    ulong RequestedTickSeq,
    ulong RetainedFromTickSeq,
    ulong LatestObservedTickSeq,
    bool IsBeforeRetainedWindow,
    bool IsTailPending,
    ObservationSnapshotResponse? Snapshot);

/// <summary>Observation Snapshot of tick T. Returns the accumulation of both layers together with the record of T itself.</summary>
/// <remarks>Held and Waited are returned as sparse lists, not per statement (statements that are held or have waited are rare, and there is no point in adding fields to every one of the statements).</remarks>
/// <param name="TickSeq">Tick of the snapshot.</param>
/// <param name="TraceUnknownRange">Has a value only when viewing within a range where Layer 2 discarded records due to the limit. <c>latestTraceStatus</c> is <c>unknown</c> for a statement whose last hit is in this range.</param>
/// <param name="Statements">Accumulation up to that tick, in order of statementId.</param>
/// <param name="Held">Statements held at a WaitPoint in that tick (both finite and infinite). Empty if none.</param>
/// <param name="Waited">Last wait per statement that finished waiting at a WaitPoint by that tick. Empty if none ever finished waiting.</param>
/// <param name="CurrentSet">Current set as of that tick (the last one switched to by that tick). null if unknown.</param>
/// <param name="Activity">Layer 1 record of that tick itself. null if there was no execution.</param>
/// <param name="Trace">Layer 2 record of that tick itself. null if there are no facts or it is before the window of Layer 2.</param>
/// <param name="ExecutionNodes">Nodes needed to follow parents all the way from the snapshot's trace events (Latest Recorded Values, hits and waits of <paramref name="Trace"/>) and <paramref name="Held"/> (in order of number). A missing number is a discarded node.</param>
[Governance.ExternalShape]
public sealed record ObservationSnapshotResponse(
    ulong TickSeq,
    TickSeqRange? TraceUnknownRange,
    IReadOnlyList<StatementObservationResponse> Statements,
    IReadOnlyList<HeldStatement> Held,
    IReadOnlyList<WaitedStatement> Waited,
    ObservationSetRef? CurrentSet,
    ActivityRecordResponse? Activity,
    TraceRecordResponse? Trace,
    IReadOnlyList<ExecutionNodeEntry> ExecutionNodes);

/// <summary>Accumulation of one statement as of tick T. Read <paramref name="LatestTrace"/> as "the value as of T" only when <paramref name="LatestTraceStatus"/> is <c>recorded</c>.</summary>
/// <param name="StatementId">Statement number in the Instrumentation Map.</param>
/// <param name="LastHitTickSeq">Last tick by that tick in which it was executed. 0 means not executed yet.</param>
/// <param name="LatestTraceStatus">Whether the values of the last time it ran were captured. For anything other than <c>recorded</c>, <paramref name="LatestTrace"/> is not the value as of that tick.</param>
/// <param name="LatestTrace">Last captured value (remains even for a hit before the window. Regardless of <paramref name="LatestTraceStatus"/>). null if nothing is recorded yet.</param>
[Governance.ExternalShape]
public sealed record StatementObservationResponse(
    int StatementId,
    ulong LastHitTickSeq,
    LatestTraceStatus LatestTraceStatus,
    RecordedTraceValueResponse? LatestTrace);

/// <summary>Latest Recorded Value of a statement. Has the hit, including the value tree, and the tick the hit belongs to.</summary>
/// <param name="TickSeq">Tick in which it was recorded.</param>
/// <param name="Hit">Hit of that tick (with the value tree).</param>
[Governance.ExternalShape]
public sealed record RecordedTraceValueResponse(
    ulong TickSeq,
    TraceHitEntry Hit);
