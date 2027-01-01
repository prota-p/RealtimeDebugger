using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Support;

/// <summary>A stub of the history supplier of an opened Recording. By default returns nothing (null). Tests that return snapshots set a function to <see cref="SnapshotSource"/>.</summary>
internal sealed class StubRecordingHistorySource : IRecordingHistorySource
{
    public Func<string, Guid, Guid, ulong, ObservationSnapshot?> SnapshotSource { get; set; } = (_, _, _, _) => null;

    public Func<string, Guid, Guid, ulong, ulong, TraceTickHistory?> TraceTickHistorySource { get; set; } = (_, _, _, _, _) => null;

    public Func<string, Guid, Guid, ulong, ulong, ActivityTickHistory?> ActivityTickHistorySource { get; set; } = (_, _, _, _, _) => null;

    public TraceTickHistory? CaptureTraceTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        TraceTickHistorySource(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(string recordingId, Guid runId, IEnumerable<long> nodeIds) => [];

    public ActivityTickHistory? CaptureActivityTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        ActivityTickHistorySource(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(string recordingId, Guid runId, Guid buildId, ulong tickSeq) =>
        SnapshotSource(recordingId, runId, buildId, tickSeq);

    /// <summary>A stub of the as-of of `Screenshot`. The default is "the run has no history".</summary>
    public Func<string, Guid, ulong, ScreenshotAsOf> ScreenshotAtSource { get; set; } = (_, _, _) => ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);

    /// <summary>A stub of `Screenshot History`. The default is "no history" (null).</summary>
    public Func<string, Guid, ulong, ulong, ScreenshotHistory?> ScreenshotHistorySource { get; set; } = (_, _, _, _) => null;

    /// <summary>The tick ranges for which `Screenshot History` was asked (material for locking in that it is rebuilt only when the visible range changes).</summary>
    public List<(ulong From, ulong To)> ScreenshotHistoryCalls { get; } = [];

    public ScreenshotAsOf GetScreenshotAt(string recordingId, Guid runId, ulong tickSeq) =>
        ScreenshotAtSource(recordingId, runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(string recordingId, Guid runId, ulong fromTickSeq, ulong toTickSeq)
    {
        ScreenshotHistoryCalls.Add((fromTickSeq, toTickSeq));
        return ScreenshotHistorySource(recordingId, runId, fromTickSeq, toTickSeq);
    }
}
