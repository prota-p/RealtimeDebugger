using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Fixtures.UI;

/// <summary>
/// The stand-in for the reader of the store, holding runs directly. The subscription adapter (<see cref="ObservationStateStore"/>) requires a DebuggerHost, so
/// this lets tests that render the Focus rules (invisible panes) or frames through DI do without standing up the observation stack.
/// For Recordings, the list (<see cref="RecordingList"/>) and the opened snapshot (<see cref="OpenedRecording"/>) are placed directly; requests to open or seek are recorded and left to the handler.
/// </summary>
internal sealed class StubObservationState : IObservationState
{
    private readonly List<RunState> _runs = [];

    public event Action<ObservationChange>? Changed;

    public IReadOnlyList<RunState> Runs => _runs;

    public ObservationConfigurationState ObservationConfiguration { get; set; } = ObservationConfigurationState.Empty;

    public List<Notice> NoticeList { get; } = [];

    public IReadOnlyList<Notice> Notices => NoticeList;

    public RunState? FindRun(Guid runId) => _runs.FirstOrDefault(run => run.RunId == runId);

    /// <summary>All live runs have a Map, so there are no unreadable projects (empty, the same as the store of the product).</summary>
    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => [];

    /// <summary>The same default as live (<c>[1, latest]</c>). For a run that is not live, answers with the recorded range of the opened Recording.</summary>
    public (ulong From, ulong To)? TickRangeOf(Guid runId)
    {
        if (FindRun(runId) is { } run)
        {
            return (1, run.TickSeq);
        }

        return OpenedRecording?.TickRangeOf(runId);
    }

    public FlightRecorderRetention FlightRecorderRetention { get; set; } = new(RingTicks: 3_000, MemoryLimitBytes: 64L << 20, TraceMemoryLimitBytes: 64L << 20, CheckpointIntervalTicks: 0);

    /// <summary>Whether there is an output destination. There is by default (has an absolute path under `.rtd/`).</summary>
    public RtdRootState RtdRoot { get; set; } = new(@"C:\repo\.rtd");

    /// <summary>The stand-in for the reader. The default is no window (null). Tests that return history plug a function in here.</summary>
    public Func<Guid, Guid, ulong, ulong, TraceTickHistory?> TraceTickHistorySource { get; set; } = (_, _, _, _) => null;

    /// <summary>The stand-in for the Layer 1 window. The default is no window (null). Tests that render the timeline plug a function in here.</summary>
    public Func<Guid, Guid, ulong, ulong, ActivityTickHistory?> ActivityTickHistorySource { get; set; } = (_, _, _, _) => null;

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        TraceTickHistorySource(runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>The Execution Node table of the run (tests of the tree fill it). Empty by default = no nodes are recorded.</summary>
    public ExecutionNodeTable ExecutionNodes { get; set; } = new();

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds) => ExecutionNodes.CollectWithAncestors(nodeIds);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq) =>
        ActivityTickHistorySource(runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>The stand-in for the Observation Snapshot at tick T. The default is no window (null). Tests that pin in LIVE plug a function in here.</summary>
    public Func<Guid, Guid, ulong, ObservationSnapshot?> ObservationSnapshotSource { get; set; } = (_, _, _) => null;

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq) => ObservationSnapshotSource(runId, buildId, tickSeq);

    /// <summary>The stand-in for the as-of of `Screenshot`. The default is no history for the run.</summary>
    public Func<Guid, ulong, ScreenshotAsOf> ScreenshotAtSource { get; set; } = (_, _) => ScreenshotAsOf.None(ScreenshotAsOfStatus.NoHistory);

    /// <summary>The stand-in for `Screenshot History`. The default is no history (null).</summary>
    public Func<Guid, ulong, ulong, ScreenshotHistory?> ScreenshotHistorySource { get; set; } = (_, _, _) => null;

    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => ScreenshotAtSource(runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq) =>
        ScreenshotHistorySource(runId, fromTickSeq, toTickSeq);

    public List<RecordingSummary> RecordingList { get; } = [];

    public IReadOnlyList<RecordingSummary> Recordings => RecordingList;

    public List<UnreadableRecording> UnreadableRecordingList { get; } = [];

    public IReadOnlyList<UnreadableRecording> UnreadableRecordings => UnreadableRecordingList;

    public OpenedRecordingState? OpenedRecording { get; set; }

    public int RefreshCount { get; private set; }

    /// <summary>The stand-in for a Freeze that completed somewhere (this window, another window, or the Control API): the list gains the Recording and every window is told.</summary>
    public void SaveRecording(RecordingSummary recording)
    {
        RecordingList.Add(recording);
        Raise(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));
    }

    public List<string> OpenCalls { get; } = [];

    public List<string> CloseCalls { get; } = [];

    public List<(string? RecordingId, Guid RunId, ulong TickSeq)> SeekCalls { get; } = [];

    /// <summary>Request to open → result. The default is cannot open (false). Tests that can open place a snapshot in <see cref="OpenedRecording"/> here and return true.</summary>
    public Func<string, Task<bool>> OpenHandler { get; set; } = _ => Task.FromResult(false);

    /// <summary>The stand-in for deleting a Recording (deletes it from <see cref="RecordingList"/> by default). The ids asked for are kept in <see cref="DeleteCalls"/>.</summary>
    public Func<string, RecordingDeleteResult> DeleteHandler { get; set; } = _ => RecordingDeleteResult.Deleted;

    public List<string> DeleteCalls { get; } = [];

    public Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        DeleteCalls.Add(recordingId);
        var result = DeleteHandler(recordingId);
        if (result == RecordingDeleteResult.Deleted)
        {
            RecordingList.RemoveAll(recording => recording.RecordingId == recordingId);
            // The real state rereads on the debugger's notification and tells every window.
            Raise(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));
        }

        return Task.FromResult(result);
    }

    /// <summary>The stand-in for reading the first and last images of a Recording (none by default). The ids asked for are kept in <see cref="PreviewCalls"/>.</summary>
    public Func<string, RecordingPreview?> PreviewSource { get; set; } = _ => null;

    public List<string> PreviewCalls { get; } = [];

    public Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        PreviewCalls.Add(recordingId);
        return Task.FromResult(PreviewSource(recordingId));
    }

    public Task RefreshRecordingsAsync(CancellationToken cancellationToken = default)
    {
        RefreshCount++;
        // The store notifies when the reread list arrives.
        Raise(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));
        return Task.CompletedTask;
    }

    /// <summary>The stand-in for a failure to reload the list (the lamp).</summary>
    public bool RecordingsRefreshFailed { get; set; }

    /// <summary>The list has been read (true by default: the real state reads it at startup).</summary>
    public bool HasListedRecordings { get; set; } = true;

    /// <summary>The stand-in for the number loaded and the limit. The default is 0 / 4.</summary>
    public OpenedRecordingUsage OpenedRecordingUsage { get; set; } = new(0, 4);

    /// <summary>The stand-in for whether the screen can be captured. It can by default.</summary>
    public ScreenshotCaptureAvailability ScreenshotCaptureAvailability { get; set; } = ScreenshotCaptureAvailability.Available;

    /// <remarks>A false from the handler means limit reached if the number is at the limit, otherwise absent or unreadable (read the same way as the per-tab store of the product).</remarks>
    public async Task<RecordingOpenResult> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        OpenCalls.Add(recordingId);
        if (await OpenHandler(recordingId))
        {
            return RecordingOpenResult.Opened;
        }

        return OpenedRecordingUsage.IsFull ? RecordingOpenResult.LimitReached : RecordingOpenResult.Unavailable;
    }

    public void CloseRecording(string recordingId)
    {
        CloseCalls.Add(recordingId);
        if (OpenedRecording?.RecordingId == recordingId)
        {
            OpenedRecording = null;
        }
    }

    public PinnedLiveState? PinnedLive { get; private set; }

    /// <summary>Places in the same way as the per-tab store of the product (LIVE uses <see cref="PinnedLiveState.Place"/>). Notifications are raised on the calling thread.</summary>
    public SeekResult Seek(string? recordingId, Guid runId, ulong tickSeq)
    {
        SeekCalls.Add((recordingId, runId, tickSeq));
        if (recordingId is not null)
        {
            return OpenedRecording is { } opened && opened.RecordingId == recordingId && opened.Seek(runId, tickSeq) ? SeekResult.Placed : SeekResult.NotAvailable;
        }

        var (next, result, changed) = PinnedLiveState.Place(PinnedLive, this, runId, tickSeq);
        if (next is null)
        {
            ReleaseLivePin();
            return result;
        }

        PinnedLive = next;
        if (changed)
        {
            Raise(new ObservationChange(ObservationChangeKind.LivePinned, runId));
        }

        return result;
    }

    public void ReleaseLivePin()
    {
        if (PinnedLive is { } pinned)
        {
            PinnedLive = null;
            Raise(new ObservationChange(ObservationChangeKind.LivePinReleased, pinned.RunId));
        }
    }

    public void Add(RunState run) => _runs.Add(run);

    /// <summary>Raises a notification in place of the observation thread (calls the subscribers on the calling thread).</summary>
    public void Raise(ObservationChange change) => Changed?.Invoke(change);
}
