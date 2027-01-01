using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>Read Port with no runs at all. What panes read when the Recording the Focus points to is not open (right after closing, before opening), so that panes need no null branch.</summary>
internal sealed class EmptyObservationRuns : IObservationRuns
{
    public static readonly EmptyObservationRuns Instance = new();

    private EmptyObservationRuns()
    {
    }

    public IReadOnlyList<RunState> Runs => [];

    public RunState? FindRun(Guid runId) => null;

    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => [];

    public (ulong From, ulong To)? TickRangeOf(Guid runId) => null;

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) => null;

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds) => [];

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) => null;

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq) => null;

    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq) => null;
}
