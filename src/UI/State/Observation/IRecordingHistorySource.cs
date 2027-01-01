using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Source of the history of the Opened Recording (mirrors the 3 Capture entries of <c>DebuggerHost</c> for Recordings). Naming is by the identity of the Execution Facts (recording id + run id + BuildId).
/// Only the subscription adapter (<see cref="SharedObservationState"/>) implements it, and <see cref="OpenedRecordingState"/> reads through it
/// (keeps "only 2 classes in the UI touch <c>DebuggerHost</c>: the store and the Request Adapter").
/// </summary>
internal interface IRecordingHistorySource
{
    TraceTickHistory? CaptureTraceTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq);

    IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(string recordingId, Guid runId, IEnumerable<long> nodeIds);

    ActivityTickHistory? CaptureActivityTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq);

    ObservationSnapshot? CaptureObservationSnapshot(string recordingId, Guid runId, Guid buildId, ulong tickSeq);

    ScreenshotAsOf GetScreenshotAt(string recordingId, Guid runId, ulong tickSeq);

    ScreenshotHistory? GetScreenshotHistory(string recordingId, Guid runId, ulong fromTickSeq, ulong toTickSeq);
}
