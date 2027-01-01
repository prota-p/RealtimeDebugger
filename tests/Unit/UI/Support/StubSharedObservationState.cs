using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Support;

/// <summary>A stub of the shared part of the observation state store. For unit tests of the per-tab store (<see cref="ObservationStateStore"/>); requests to open are recorded and left to the handler.</summary>
internal sealed class StubSharedObservationState : ISharedObservationState
{
    private readonly List<RunState> _runs = [];

    public event Action<ObservationChange>? Changed;

    public IReadOnlyList<RunState> Runs => _runs;

    public RunState? FindRun(Guid runId) => _runs.FirstOrDefault(run => run.RunId == runId);

    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => [];

    public (ulong From, ulong To)? TickRangeOf(Guid runId) => FindRun(runId) is { } run ? (1, run.TickSeq) : null;

    /// <summary>A stub of the Flight Recorder window of a live run (one for all projects). The default is "no window" (null).</summary>
    public ProjectFlightRecorder? Window { get; set; }

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) => Window?.CaptureTraceTickHistory(fromTickSeq, toTickSeq);

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds) => [];

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) => Window?.CaptureActivityTickHistory(fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq) => Window?.CaptureSnapshot(tickSeq);

    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq) => null;

    public ObservationConfigurationState ObservationConfiguration { get; set; } = ObservationConfigurationState.Empty;

    public IReadOnlyList<Notice> Notices { get; set; } = [];

    public FlightRecorderRetention FlightRecorderRetention { get; set; } = new(RingTicks: 3_000, MemoryLimitBytes: 64L << 20, TraceMemoryLimitBytes: 64L << 20, CheckpointIntervalTicks: 0);

    public RtdRootState RtdRoot { get; set; } = new(@"C:\repo\.rtd");

    public List<RecordingSummary> RecordingList { get; } = [];

    public IReadOnlyList<RecordingSummary> Recordings => RecordingList;

    public List<UnreadableRecording> UnreadableRecordingList { get; } = [];

    public IReadOnlyList<UnreadableRecording> UnreadableRecordings => UnreadableRecordingList;

    public OpenedRecordingUsage OpenedRecordingUsage { get; set; } = new(0, 4);

    public ScreenshotCaptureAvailability ScreenshotCaptureAvailability { get; set; } = ScreenshotCaptureAvailability.Available;

    public List<string> OpenCalls { get; } = [];

    /// <summary>Request to open → snapshot. The default is "cannot be opened" (null).</summary>
    public Func<string, Task<OpenedRecordingState?>> OpenHandler { get; set; } = _ => Task.FromResult<OpenedRecordingState?>(null);

    public Task RefreshRecordingsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default) => Task.FromResult(RecordingDeleteResult.NotFound);

    public Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default) => Task.FromResult<RecordingPreview?>(null);

    public bool RecordingsRefreshFailed => false;

    public bool HasListedRecordings { get; set; } = true;

    public Task<OpenedRecordingState?> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        OpenCalls.Add(recordingId);
        return OpenHandler(recordingId);
    }

    public void Add(RunState run) => _runs.Add(run);

    /// <summary>Raises a notification in place of the observation thread.</summary>
    public void Raise(ObservationChange change) => Changed?.Invoke(change);
}
