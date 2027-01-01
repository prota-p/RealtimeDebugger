using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>Read port of the Flight Recorder window. Resolves what was named (the identity of the Execution Facts = run id + BuildId) to the aggregate, and returns the records of a tick range (both layers), the Observation Snapshot at tick T, and the retention window.</summary>
/// <remarks>
/// Resolution from the name (ProjectStableKey) is owned by <see cref="ProjectResolution"/>. If the resolution fails (the run is unregistered or already ended, or the build is not in the run), returns null, not an exception
/// (the Trace Log of the UI keeps its snapshot after the run ends, so being unreadable is a normal case).
/// </remarks>
internal sealed class FlightRecorderQueryService(ProcessRepository processRepository, DebuggerHostOptions options)
{
    private readonly ProcessRepository _processRepository = processRepository;

    /// <summary>The retention window (number of ticks, memory limit of each layer). options is the authority for the numbers; this does not copy them and assembles the value each time.</summary>
    public FlightRecorderRetention Retention => new(
        options.FlightRecorderRingTicks,
        options.FlightRecorderMemoryLimitBytesPerProject,
        options.FlightRecorderTraceMemoryLimitBytesPerProject,
        options.FlightRecorderCheckpointIntervalTicks);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => Resolve(runId, buildId)?.CaptureActivityTickHistory(fromTickSeq, toTickSeq);

    public (ActivityTickHistory Activity, TraceTickHistory Trace)? CaptureObservationRecords(
        Guid runId,
        Guid buildId,
        ulong fromTickSeq,
        ulong toTickSeq)
        => Resolve(runId, buildId)?.CaptureObservationRecords(fromTickSeq, toTickSeq);

    public (ulong RetainedFromTickSeq, ulong LatestObservedTickSeq, ObservationSnapshot? Snapshot)? CaptureSnapshotWithBoundary(
        Guid runId,
        Guid buildId,
        ulong tickSeq)
        => Resolve(runId, buildId)?.CaptureObservationSnapshotWithBoundary(tickSeq);

    public ObservationSnapshot? CaptureSnapshot(Guid runId, Guid buildId, ulong tickSeq)
        => Resolve(runId, buildId)?.CaptureSnapshot(tickSeq);

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => Resolve(runId, buildId)?.CaptureTraceTickHistory(fromTickSeq, toTickSeq);

    public ExecutionNodeTable? GetExecutionNodes(Guid runId) => _processRepository.GetByRunId(runId)?.ExecutionNodes;

    private ObservedProject? Resolve(Guid runId, Guid buildId)
        => _processRepository.GetByRunId(runId)?.GetProject(buildId);
}
