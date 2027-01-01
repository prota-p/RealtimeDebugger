using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Domain.Models.Recording;

/// <summary>A Recording that Observation loaded as read-only history. Several can be loaded at the same time (up to <c>OpenedRecordingLimit</c>), and each is read through the same ports as the live Flight Recorder (tick range, tick T).</summary>
/// <remarks>
/// The history of each run × project is held by a ProjectFlightRecorder restored by the read codec, and the semantics of Capture (boundaries, checkpoints, folding) are identical to live.
/// Immutable after restoration (the Record family is not called). Designation uses the same identity of observed facts as live (RunId + BuildId).
/// The coordinate system (the bundled Map) is also held per project. null if not bundled, in which case the facts can be read but cannot be drawn on the source.
/// </remarks>
[DomainRole(DomainRole.AggregateRoot)]
internal sealed class OpenedRecording
{
    private readonly Dictionary<(Guid RunId, Guid BuildId), RestoredProject> _projects;

    public OpenedRecording(
        string recordingId,
        DateTimeOffset frozenAt,
        string? note,
        Dictionary<(Guid RunId, Guid BuildId), RestoredProject> projects)
    {
        RecordingId = recordingId;
        FrozenAt = frozenAt;
        Note = note;
        _projects = projects;
    }

    public string RecordingId { get; }

    public DateTimeOffset FrozenAt { get; }

    public string? Note { get; }

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => Find(runId, buildId)?.Recorder.CaptureActivityTickHistory(fromTickSeq, toTickSeq);

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => Find(runId, buildId)?.Recorder.CaptureTraceTickHistory(fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureSnapshot(Guid runId, Guid buildId, ulong tickSeq)
        => Find(runId, buildId)?.Recorder.CaptureSnapshot(tickSeq);

    /// <summary>Restoration result of a run × project. null for a project whose restoration was skipped.</summary>
    public RestoredProject? Find(Guid runId, Guid buildId)
        => _projects.GetValueOrDefault((runId, buildId));
}

/// <summary>One project restored from a Recording: the history of both layers (recorder) and the Map of the bundled Build Snapshot (null if not bundled).</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed record RestoredProject(Guid BuildId, ProjectFlightRecorder Recorder, ProjectInstrumentationMap? InstrumentationMap);
