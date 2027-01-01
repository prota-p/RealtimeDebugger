using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// The run family of the Read Port: the list and lookup of runs, and queries for the history of run × project (tick range, tick T).
/// Live (<see cref="IObservationState"/>) and the Opened Recording (<see cref="OpenedRecordingState"/>) implement it in the same form, and
/// the mode of the Focus chooses which to read (<c>FocusRuns.Of</c>). Panes and Projections do not know which they are reading (item 3 of ui-internals.md「設計原則（骨格）」).
/// </summary>
internal interface IObservationRuns
{
    /// <summary>In start order (newer runs last). Ended runs also stay.</summary>
    IReadOnlyList<RunState> Runs { get; }

    RunState? FindRun(Guid runId);

    /// <summary>
    /// Projects of the run for which no snapshot could be built (no bundled Map, restoration skipped). Material for the marks in Explorer.
    /// Empty for families that have snapshots (live, the Read Port without runs).
    /// </summary>
    IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId);

    /// <summary>
    /// The tick range for which history of the run can be queried (live = all ticks of the run, Recording = the recorded range). null if there is no run.
    /// Trace Log and the Timeline decide the visible range by this (the result of Capture answers whether what precedes the start of the window remains).
    /// </summary>
    (ulong From, ulong To)? TickRangeOf(Guid runId);

    /// <summary>Extracts the Layer 2 history of run × project by tick range. null if there is no window (the run ended, registration removed, project not in the Recording).</summary>
    TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq);

    /// <summary>
    /// From the node numbers of trace events (hits, waits), returns the Execution Nodes needed to follow all parents, in number order (parents first).
    /// Numbers not in the table are not returned (the reading side reads this as "no record of the parent"). Empty if there is no run.
    /// </summary>
    IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds);

    /// <summary>Extracts the Layer 1 history (sequence of Activity Diffs) of run × project by tick range. null if there is no window.</summary>
    ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq);

    /// <summary>The Observation Snapshot of run × project as of tick T (accumulation of both layers + the record of T). null if there is no window or T precedes the window.</summary>
    ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq);

    /// <summary>The screen of the run as of tick T (as-of). `Screenshot` is of the run dimension, so no project is named. When it cannot be returned, the reason is in Status.</summary>
    ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq);

    /// <summary>`Screenshot History` of run × tick range (thumbnails and coverage rows). null if there is no history.</summary>
    ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq);
}
