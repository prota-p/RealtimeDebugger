using RealtimeDebugger.Observation.Public.Screenshots;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.UI.Eventing;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Shared part of the Observation State Store (one per debugger process; the copy of facts common to everyone). For its contents, see ui-internals.md「観測状態ストアの中身」.
/// </summary>
/// <remarks>
/// <para>
/// Subscription adapter of <c>DebuggerHost</c>, and **the only class in the UI that reads <c>DebuggerHost</c>**. Copies values that cannot be taken outside the callback while inside the window, and
/// <see cref="ObservationRunStore"/> has the update rules (so that they are unit-testable without DI). History is not duplicated but queried with <see cref="CaptureTraceTickHistory"/>.
/// Panes see the per-Viewpoint <see cref="ObservationStateStore"/> and do not see this directly. The snapshots of Recordings are also placed there.
/// </para>
/// <para>
/// Updates come from the observation thread. Notification is always done every tick and never thinned in the store (intensity changes even on a tick without hits).
/// The pane side does the narrowing: <see cref="RenderScheduler"/> for the number of renders, and <c>ShouldRender</c> of the components for the amount drawn.
/// </para>
/// </remarks>
internal sealed class SharedObservationState : ISharedObservationState, IRecordingHistorySource, IDisposable
{
    private readonly DebuggerHost _debuggerHost;
    private readonly ILogger<SharedObservationState> _log;
    private readonly ObservationRunStore _runs = new();

    // Runs for which taking in a tick failed and which are taken again from a snapshot at the next tick (read and written only by the observation thread).
    private readonly HashSet<Guid> _runsToResync = [];

    private readonly RecordingListRefresh _recordings;

    // Rereads started by the debugger's notification: 0 = none, 1 = running, 2 = running and another change arrived (N deletes fold into one more reread, not N).
    private int _recordingsRereadState;
    private OpenedRecordingUsage _openedRecordingUsage;

    // The snapshot of intent does not have a single writer (ObservationConfigurationChanged is on the thread of the side that operated, the persistence state on the writer's thread), so replacement is serialized with a short lock.
    private readonly Lock _observationConfigurationGate = new();
    private ObservationConfigurationState _observationConfiguration = ObservationConfigurationState.Empty;

    // The copy of Notices also has multiple writers (the raisers' threads), so replacement is serialized with a short lock.
    private readonly Lock _noticeGate = new();
    private NoticeState _notices;

    /// <remarks>
    /// <para>
    /// Facts have 2 entrances: <b>the event stream</b> (subscription) and <b>the bulk query</b> (<see cref="SyncFromHost"/>).
    /// `ProcessConnected` of a debuggee that was already running was raised before the store was constructed and is not sent again, so
    /// the registration of that run comes only from the latter. They are separate operations, so arrival order is not guaranteed.
    /// </para>
    /// <para>
    /// <b>Subscribe first</b>. In the reverse order, a debuggee that connects in the gap between the query and the subscription
    /// takes neither route and disappears permanently. With subscription first, all that happens is the temporary inversion
    /// "a tick is known before registration", which <c>ObservationRunStore</c> reconciles by creating a provisional run.
    /// </para>
    /// <para>
    /// If the host constructed the store before starting to listen, the window itself would disappear, but that invariant would exist only in the wiring order, and
    /// breaking it would show nothing. A form where the RCL is correct only by depending on the host's wiring order is not adopted.
    /// </para>
    /// </remarks>
    public SharedObservationState(DebuggerHost debuggerHost, ILogger<SharedObservationState> logger)
    {
        _debuggerHost = debuggerHost;
        _log = logger;
        _recordings = new RecordingListRefresh(logger);
        _debuggerHost.ProcessConnected += OnProcessConnected;
        _debuggerHost.ProcessTerminated += OnProcessTerminated;
        _debuggerHost.ObservationTickReceived += OnObservationTick;
        _debuggerHost.ObservationConfigurationBindingReported += OnBindingReported;
        _debuggerHost.ObservationConfigurationChanged += OnObservationConfigurationChanged;
        _debuggerHost.ObservationConfigurationAppliedReported += OnCompilationFeedbackReceived;
        _debuggerHost.ObservationConfigurationPersistenceStateChanged += OnPersistenceStateChanged;
        _debuggerHost.NoticeReported += OnNoticeReported;
        _debuggerHost.ScreenshotCoverageChanged += OnScreenshotCoverageChanged;
        _debuggerHost.ScreenshotCaptureAvailabilityChanged += OnScreenshotCaptureAvailabilityChanged;
        _debuggerHost.OpenedRecordingUsageChanged += OnOpenedRecordingUsageChanged;
        _debuggerHost.RecordingsChanged += OnRecordingsChanged;
        FlightRecorderRetention = debuggerHost.FlightRecorderRetention;
        RtdRoot = debuggerHost.RtdRoot;
        _notices = NoticeState.Empty(debuggerHost.NoticeRetentionCount);

        SyncFromHost();
        SyncObservationConfigurationFromHost();
        SyncNoticesFromHost();
        SyncScreenshotCoverageFromHost();
        // Read after subscribing, so any change in between is caught up by the event (the value is replaced, so arriving twice does no harm).
        _openedRecordingUsage = debuggerHost.GetOpenedRecordingUsage();
        // Read once here through the same path as a change, so the two cannot race into an old list.
        OnRecordingsChanged();
    }

    /// <summary>Raised when facts change. The raiser is the observation thread. The argument is "what changed".</summary>
    public event Action<ObservationChange>? Changed;

    /// <summary>In start order (newer runs last). Ended runs also stay.</summary>
    public IReadOnlyList<RunState> Runs => _runs.Runs;

    public RunState? FindRun(Guid runId) => _runs.FindRun(runId);

    /// <summary>All live runs are registered with a Map, so unreadable projects do not occur (empty, to keep the form of the Read Port the same as for Recordings).</summary>
    public IReadOnlyList<RecordingProjectSummary> UnreadableProjectsOf(Guid runId) => [];

    /// <summary>Tick range of a live run. Ticks are 1-based, so regardless of whether they remain in the window, what can be queried is <c>[1, latest]</c>.</summary>
    public (ulong From, ulong To)? TickRangeOf(Guid runId) => _runs.FindRun(runId) is { } run ? (1, run.TickSeq) : null;

    /// <summary>State around configuration that does not belong to a run. Holds the immutable snapshot of <c>DebuggerHost</c> as is (does not copy).</summary>
    public ObservationConfigurationState ObservationConfiguration => Volatile.Read(ref _observationConfiguration);

    /// <summary>Copy of the Notices (an immutable sequence in ascending order of Sequence). The values are the immutable records of <c>DebuggerHost</c> as is.</summary>
    public IReadOnlyList<Notice> Notices => Volatile.Read(ref _notices).Notices;

    /// <summary>Retention window of the Flight Recorder. The authority for the number is <c>DebuggerHost</c> (immutable after startup, so it is copied once at construction).</summary>
    public FlightRecorderRetention FlightRecorderRetention { get; }

    /// <summary>Whether there is an output destination. It does not change after startup, so it is copied once at construction.</summary>
    public RtdRootState RtdRoot { get; }

    /// <summary>Extracts the Layer 2 history (sequence of Trace Tick Records) of run × project by tick range from the window of the Flight Recorder.</summary>
    /// <remarks>
    /// A thin relay to Capture of <c>DebuggerHost</c>. Naming is by the identity of the Execution Facts (run id + BuildId), the same as the keys of the UI (projects without a key can also be read).
    /// null if there is no window because the run ended or registration was removed (snapshots and Recordings are for viewing ended runs). Capture takes a lock that excludes the observation thread, so
    /// the caller (the renderer) must query only the tick range that is visible.
    /// </remarks>
    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _debuggerHost.CaptureTraceTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds)
        => _debuggerHost.CollectExecutionNodes(runId, nodeIds);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _debuggerHost.CaptureActivityTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq)
        => _debuggerHost.CaptureObservationSnapshot(runId, buildId, tickSeq);

    // `Screenshot` is of the run dimension (the screen belongs to the process), so it is relayed as is without resolving a project.
    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq) => _debuggerHost.GetScreenshotAt(runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => _debuggerHost.GetScreenshotHistory(runId, fromTickSeq, toTickSeq);

    ScreenshotAsOf IRecordingHistorySource.GetScreenshotAt(string recordingId, Guid runId, ulong tickSeq)
        => _debuggerHost.GetScreenshotAt(recordingId, runId, tickSeq);

    ScreenshotHistory? IRecordingHistorySource.GetScreenshotHistory(string recordingId, Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => _debuggerHost.GetScreenshotHistory(recordingId, runId, fromTickSeq, toTickSeq);

    /// <summary>List of Recordings (copy of the index). Replacement of an immutable sequence.</summary>
    public IReadOnlyList<RecordingSummary> Recordings => _recordings.Current.Recordings;

    /// <summary>Recordings whose index cannot be read (name and reason; a lamp). Replaced by the same reread as <see cref="Recordings"/>.</summary>
    public IReadOnlyList<UnreadableRecording> UnreadableRecordings => _recordings.Current.Unreadable;

    /// <summary>Number of loaded Recordings and the limit (copy of the state of the whole debugger). The value is the immutable record of <c>DebuggerHost</c> as is.</summary>
    public OpenedRecordingUsage OpenedRecordingUsage => Volatile.Read(ref _openedRecordingUsage);

    /// <summary>Reads the current value of Observation every time it is read (changes are only notified; no copy is held).</summary>
    public ScreenshotCaptureAvailability ScreenshotCaptureAvailability => _debuggerHost.ScreenshotCaptureAvailability;

    /// <summary>The last requested reread of the list failed (the list may be old; a lamp).</summary>
    public bool RecordingsRefreshFailed => _recordings.Failed;

    public bool HasListedRecordings => _recordings.HasListed;

    public Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
        => _debuggerHost.DeleteRecordingAsync(recordingId, cancellationToken);

    public Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default)
        => _debuggerHost.GetRecordingPreviewAsync(recordingId, cancellationToken);

    /// <summary>Reads the list again from the index (among overlapping rereads, the one requested later wins; a failure is not thrown but made a state; <see cref="RecordingListRefresh"/>).</summary>
    public async Task RefreshRecordingsAsync(CancellationToken cancellationToken = default)
    {
        if (await _recordings.RefreshAsync(_debuggerHost.GetRecordingsAsync, cancellationToken).ConfigureAwait(false))
        {
            NotifyChanged(new ObservationChange(ObservationChangeKind.RecordingsListed, Guid.Empty));
        }
    }

    /// <remarks>
    /// The snapshots are placed as of the end of the record before being returned (half-placed snapshots are never shown to readers). The snapshots hold the lease from Observation, which is returned when
    /// the storage location (the Viewpoint's slot) lets go of them. This class does not keep the snapshots, so it does not notify whether opening succeeded either (the storage location does).
    /// </remarks>
    public async Task<OpenedRecordingState?> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        var lease = await _debuggerHost.OpenRecordingAsync(recordingId, cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            return null;
        }

        var opened = BuildOpenedRecording(lease);
        foreach (var run in opened.Runs)
        {
            if (opened.TickRangeOf(run.RunId) is { } range)
            {
                opened.Seek(run.RunId, range.To);
            }
        }

        return opened;
    }

    TraceTickHistory? IRecordingHistorySource.CaptureTraceTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _debuggerHost.CaptureTraceTickHistory(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    IReadOnlyList<ExecutionNodeEntry> IRecordingHistorySource.CollectExecutionNodes(string recordingId, Guid runId, IEnumerable<long> nodeIds)
        => _debuggerHost.CollectExecutionNodes(recordingId, runId, nodeIds);

    ActivityTickHistory? IRecordingHistorySource.CaptureActivityTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _debuggerHost.CaptureActivityTickHistory(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    ObservationSnapshot? IRecordingHistorySource.CaptureObservationSnapshot(string recordingId, Guid runId, Guid buildId, ulong tickSeq)
        => _debuggerHost.CaptureObservationSnapshot(recordingId, runId, buildId, tickSeq);

    /// <summary>Builds the snapshots of a Recording from the copy of the index. The coordinate system is drawn only from `builds/` on the Recording side, and a project without a bundled Map is held by name only, as "unreadable".</summary>
    private OpenedRecordingState BuildOpenedRecording(OpenedRecordingLease lease)
    {
        var summary = lease.Summary;
        var runs = new List<RunState>(summary.Runs.Count);
        var unreadable = new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>();
        foreach (var run in summary.Runs)
        {
            // A Recording is a past run, so it is treated as ended (whether Inspect is possible is decided by the live run with the same id). Parts of the Run Summary not in the index (machine name, entry assembly) are empty.
            var state = new RunState(run.RunId, new RunSummary(run.ProcessId, run.ProcessName, string.Empty, string.Empty, run.UserLabel ?? string.Empty, run.StartedAt));
            state.MarkTerminated();

            // The marks of the run (observations that could not be put in the record) are a copy from the index. Shown in the first row of Trace Log, as for live.
            state.ApplyUnrecorded(run.Unrecorded);

            List<RecordingProjectSummary>? unreadableProjects = null;
            List<RecordingProjectReadIssue>? issues = null;
            foreach (var project in run.Projects)
            {
                // It was just opened, so there is always a report for a project in the index. If absent, treat it as not read (never remove it silently).
                var opened = _debuggerHost.GetRecordingProject(summary.RecordingId, run.RunId, project.BuildId);
                var issue = new RecordingProjectReadIssue(
                    project.BuildId,
                    opened?.InstrumentationMap?.ProjectName ?? project.ProjectName,
                    opened?.Status ?? RecordingProjectReadStatus.Broken,
                    opened?.MapState ?? RecordingMapState.NotBundled,
                    opened?.UnreadableLines ?? 0);
                if (opened?.InstrumentationMap is { } map && !issue.IsUnreadable)
                {
                    // Never fall back to the current disk (a self-contained artifact): the root is empty, and the source is only the bundled storage location.
                    state.GetOrAddProject(project.BuildId, () => new RunProjectState(
                        project.BuildId,
                        map.ProjectName,
                        map,
                        new ProjectSourceSnapshot(
                            string.Empty,
                            opened.BuildSnapshotDirectory,
                            [],
                            opened.BuildSnapshot?.MissingSourceFiles,
                            opened.BuildSnapshot?.Source == BuildSnapshotSource.Unknown)));
                }
                else
                {
                    (unreadableProjects ??= []).Add(project);
                }

                if (issue.IsUnreadable || issue.UnreadableLines > 0)
                {
                    (issues ??= []).Add(issue);
                }
            }

            // Projects that Freeze did not put in are also shown with name and reason, like projects that could not be read (never let it be read as "there was none"). Those with an empty record really have nothing, so they are not shown.
            foreach (var notFrozen in run.NotFrozen.Where(project => project.Reason != RecordingNotFrozenReason.Empty))
            {
                var name = notFrozen.ProjectName.Length > 0 ? notFrozen.ProjectName : notFrozen.BuildId.ToString("N")[..8];
                (unreadableProjects ??= []).Add(new RecordingProjectSummary(name, ProjectStableKey: null, notFrozen.BuildId, 0, 0, BuildSnapshotSource.NotAvailable, BuildSnapshotMissingReason.NotBundled));
                (issues ??= []).Add(new RecordingProjectReadIssue(
                    notFrozen.BuildId, name, RecordingProjectReadStatus.Restored, RecordingMapState.Bundled, 0, notFrozen.Reason));
            }

            if (unreadableProjects is not null)
            {
                unreadable[run.RunId] = unreadableProjects;
            }

            if (issues is not null)
            {
                state.ApplyRecordingReadIssues(issues);
            }

            // The node file (per run). It was just opened, so there is always a report. If absent, treat it as not read (never remove it silently).
            var openedRun = _debuggerHost.GetRecordingRun(summary.RecordingId, run.RunId);
            if (openedRun is null || openedRun.HasExecutionNodesGap)
            {
                state.ApplyRecordingNodeReadIssue(new RecordingNodeReadIssue(
                    openedRun?.ExecutionNodesStatus ?? RecordingExecutionNodesReadStatus.Broken, openedRun?.ExecutionNodesUnreadableLines ?? 0));
            }

            runs.Add(state);
        }

        return new OpenedRecordingState(summary, runs, unreadable, this, lease);
    }

    public void Dispose()
    {
        _debuggerHost.ProcessConnected -= OnProcessConnected;
        _debuggerHost.ProcessTerminated -= OnProcessTerminated;
        _debuggerHost.ObservationTickReceived -= OnObservationTick;
        _debuggerHost.ObservationConfigurationBindingReported -= OnBindingReported;
        _debuggerHost.ObservationConfigurationChanged -= OnObservationConfigurationChanged;
        _debuggerHost.ObservationConfigurationAppliedReported -= OnCompilationFeedbackReceived;
        _debuggerHost.ObservationConfigurationPersistenceStateChanged -= OnPersistenceStateChanged;
        _debuggerHost.NoticeReported -= OnNoticeReported;
        _debuggerHost.ScreenshotCoverageChanged -= OnScreenshotCoverageChanged;
        _debuggerHost.ScreenshotCaptureAvailabilityChanged -= OnScreenshotCaptureAvailabilityChanged;
        _debuggerHost.OpenedRecordingUsageChanged -= OnOpenedRecordingUsageChanged;
        _debuggerHost.RecordingsChanged -= OnRecordingsChanged;
    }

    private void SyncFromHost()
    {
        foreach (var process in _debuggerHost.GetProcesses())
        {
            _runs.ApplyRegistration(CopyRegistration(process));
        }
    }

    /// <summary>Takes in bulk, through the read port, the state around configuration that existed before the subscription (the intent restored from files at startup, settled bindings and feedback, load failures). After that, differences are followed by events.</summary>
    /// <remarks>Subscription comes first, so the read port and an event may carry the same change twice. Intent, bindings, and feedback are all folded idempotently by revision, so neither order nor duplication breaks the display.</remarks>
    private void SyncObservationConfigurationFromHost()
    {
        var view = _debuggerHost.GetObservationConfiguration();
        ReplaceObservationConfiguration(current => current.WithSnapshot(view.Snapshot).WithPersistence(view.Persistence));

        foreach (var report in view.BindingReports)
        {
            _runs.ApplyBindingReport(ToSnapshot(report));
        }

        foreach (var feedback in view.AppliedReports)
        {
            _runs.ApplyCompilationFeedback(feedback);
        }
    }

    private void ReplaceObservationConfiguration(Func<ObservationConfigurationState, ObservationConfigurationState> update)
    {
        lock (_observationConfigurationGate)
        {
            _observationConfiguration = update(_observationConfiguration);
        }
    }

    /// <summary>Takes in bulk, through the read port, the Notices raised before the subscription. Subscription comes first, so they may arrive twice with events, but they are folded idempotently by Sequence.</summary>
    private void SyncNoticesFromHost()
    {
        var notices = _debuggerHost.GetNotices();
        lock (_noticeGate)
        {
            _notices = _notices.WithAll(notices);
        }
    }

    /// <summary>Takes in bulk, through the read port, the `Screenshot Coverage` settled before the subscription (the capture worker starts running before the store). After that, differences are followed by events.</summary>
    private void SyncScreenshotCoverageFromHost()
    {
        foreach (var (key, coverage) in _debuggerHost.ScreenshotCoverage)
        {
            _runs.ApplyScreenshotCoverage(new ScreenshotCoverageChanged(key, coverage));
        }
    }

    private void OnScreenshotCoverageChanged(ScreenshotCoverageChanged change)
    {
        var result = _runs.ApplyScreenshotCoverage(change);
        if (result is null)
        {
            // Addressed to an unknown run (e.g. a run that ended before the store subscribed), or already the same value. Normal as a fact.
            _log.LogDebug("Screenshot coverage for an unknown or unchanged target: RunId={RunId}, ProjectStableKey={ProjectStableKey}",
                change.Key.RunId, change.Key.ProjectStableKey);
            return;
        }

        NotifyChanged(result);
    }

    /// <summary>Whether capture is possible (a lamp) changed. How the capture state of all runs appears changes, so it is notified as a change regardless of run.</summary>
    private void OnScreenshotCaptureAvailabilityChanged()
        => NotifyChanged(new ObservationChange(ObservationChangeKind.ScreenshotCoverageChanged, Guid.Empty));

    /// <summary>The set of saved Recordings changed (a Freeze or a delete, from any window or the Control API): reread the list, which notifies every window.</summary>
    private void OnRecordingsChanged()
    {
        if (Interlocked.Exchange(ref _recordingsRereadState, 2) != 0)
        {
            return;
        }

        _ = RereadRecordingsUntilQuietAsync();
    }

    private async Task RereadRecordingsUntilQuietAsync()
    {
        do
        {
            Volatile.Write(ref _recordingsRereadState, 1);
            try
            {
                await RefreshRecordingsAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _recordings.ReportRereadFailed();
                _log.LogWarning(ex, "Recording list could not be reread after a change; the list may be stale.");
            }
        }
        while (Interlocked.CompareExchange(ref _recordingsRereadState, 0, 1) != 1);
    }

    private void OnOpenedRecordingUsageChanged(OpenedRecordingUsage usage)
    {
        Volatile.Write(ref _openedRecordingUsage, usage);
        NotifyChanged(new ObservationChange(ObservationChangeKind.OpenedRecordingUsageChanged, Guid.Empty));
    }

    private void OnNoticeReported(Notice notice)
    {
        lock (_noticeGate)
        {
            _notices = _notices.With(notice);
        }

        NotifyChanged(new ObservationChange(ObservationChangeKind.NoticeReported, Guid.Empty));
    }

    private void OnObservationConfigurationChanged(ObservationConfigurationSnapshot snapshot)
    {
        ReplaceObservationConfiguration(current => current.WithSnapshot(snapshot));
        NotifyChanged(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
    }

    private void OnPersistenceStateChanged(ObservationConfigurationPersistenceState state)
    {
        ReplaceObservationConfiguration(current => current.WithPersistence(state));
        NotifyChanged(new ObservationChange(ObservationChangeKind.ObservationConfigurationChanged, Guid.Empty));
    }

    private void OnCompilationFeedbackReceived(ObservationConfigurationAppliedReport feedback)
    {
        var change = _runs.ApplyCompilationFeedback(feedback);
        if (change is null)
        {
            // Addressed to an unknown run × project (e.g. a run that ended before the store subscribed), or an old revision. Normal as a fact.
            _log.LogDebug("Compilation feedback for an unknown or stale target: RunId={RunId}, BuildId={BuildId}, Revision={Revision}",
                feedback.RunId, feedback.BuildId, feedback.Revision);
            return;
        }

        NotifyChanged(change);
    }

    private void OnProcessConnected(ProcessConnectedEventArgs args)
    {
        var process = _debuggerHost.GetProcess(args.RunId);
        var change = process is not null
            ? _runs.ApplyRegistration(CopyRegistration(process))
            : new ObservationChange(ObservationChangeKind.RunRegistered, args.RunId);

        NotifyChanged(change);
    }

    private void OnProcessTerminated(ProcessTerminatedEventArgs args)
    {
        if (!_runs.MarkTerminated(args.RunId, args.End, args.Unrecorded))
        {
            // A run that connected and ended before the store subscribed. Normal as a fact, but if frequent, it is a clue to suspect the wiring order.
            _log.LogDebug(
                "Termination notice for an unknown run: RunId={RunId}",
                args.RunId);
        }

        NotifyChanged(new ObservationChange(ObservationChangeKind.RunTerminated, args.RunId));
    }

    private void OnObservationTick(ObservationTickUpdate update)
    {
        ObservationChange change;
        try
        {
            // update and enumerations obtained from it cannot be taken outside the callback. Copy all needed values here.
            var tick = CopyTick(update);
            change = _runs.ApplyTick(tick, buildId => FindProjectSource(update.RunId, buildId));
            if (_runsToResync.Contains(update.RunId))
            {
                Resync(update.RunId, update.TickSeq);
            }
        }
        catch (Exception ex)
        {
            // A tick that failed to be taken in is missing from the screen (the heat and latest values are off). The original, the Flight Recorder, is intact, so
            // the run is taken again from a snapshot at the next tick. While it keeps failing, the run is marked "the screen has not caught up".
            _runsToResync.Add(update.RunId);
            _runs.FindRun(update.RunId)?.ReportDisplayBehind();
            change = new ObservationChange(ObservationChangeKind.Tick, update.RunId);
            _log.LogWarning(ex, "Failed to apply an observation tick to the UI; the run will be resynced from the Flight Recorder. RunId={RunId}, TickSeq={TickSeq}",
                update.RunId, update.TickSeq);
        }

        NotifyChanged(change);
    }

    /// <summary>After a tick that failed to be taken in, replaces all projects of the run with the snapshot of the Flight Recorder (the current tick) (observation thread).</summary>
    private void Resync(Guid runId, ulong tickSeq)
    {
        if (_runs.FindRun(runId) is not { } run)
        {
            _runsToResync.Remove(runId);
            return;
        }

        var missing = 0;
        foreach (var project in run.Projects)
        {
            if (_debuggerHost.CaptureObservationSnapshot(runId, project.BuildId, tickSeq) is { } snapshot)
            {
                project.ApplySnapshot(snapshot);
            }
            else
            {
                missing++;
            }
        }

        if (missing > 0)
        {
            // While projects whose snapshot cannot be captured remain, never say "caught up". Retry at the next tick (can happen every tick, so Debug; the screen says it with the mark on the run row in Explorer).
            // Only the move to "not catching up" is a Warning (the title of the mark says "details are in the log", so it is left in the log at the usual level).
            var wasCatchingUp = run.DisplayLag != RunDisplayLag.NotCatchingUp;
            run.ReportDisplayBehind();
            if (wasCatchingUp)
            {
                _log.LogWarning("Run resync could not capture a snapshot for some projects; the display is not catching up. RunId={RunId}, TickSeq={TickSeq}, Missing={Missing}",
                    runId, tickSeq, missing);
                return;
            }

            _log.LogDebug("Run resync could not capture a snapshot for some projects; retrying on the next tick. RunId={RunId}, TickSeq={TickSeq}, Missing={Missing}",
                runId, tickSeq, missing);
            return;
        }

        _runsToResync.Remove(runId);
        run.MarkDisplayCaughtUp();
        _log.LogInformation("Run resynced from the Flight Recorder after a failed tick: RunId={RunId}, TickSeq={TickSeq}", runId, tickSeq);
    }

    private void OnBindingReported(ObservationConfigurationBindingReport report) => NotifyChanged(_runs.ApplyBindingReport(ToSnapshot(report)));

    private static BindingReportSnapshot ToSnapshot(ObservationConfigurationBindingReport report) =>
        new(
            report.ObservationConfigurationKind,
            report.Revision,
            report.ProjectStableKey,
            report.BuildId,
            [.. report.EntryResults.Select(entry => new BindingEntrySnapshot(entry.StatementId, entry.Expression, entry.Status, entry.Reason))]);

    private void NotifyChanged(ObservationChange change) =>
        StateChangeNotifier.Notify(
            _log, Changed, change,
            "Observation state subscriber failed: Kind={Kind}, RunId={RunId}", change.Kind, change.RunId);

    private RunRegistrationSnapshot CopyRegistration(ObservedProcess process) =>
        new(
            process.RunId,
            new RunSummary(
                process.ProcessId,
                process.ProcessName,
                process.MachineName,
                process.EntryAssemblyName,
                process.UserLabel,
                process.RunStartedAt),
            [.. process.Projects.Values
                .Select(project => new ProjectRegistrationSnapshot(
                    project.BuildId,
                    project.ProjectName,
                    CopySource(project),
                    project.InstrumentationMap))]);

    /// <summary>Copies from Observation where the source is (the root on the current disk, the storage location of the Build Snapshot and the files not in it, drift).</summary>
    private ProjectSourceSnapshot CopySource(ObservedProject project) =>
        new(
            project.ProjectRootPath,
            _debuggerHost.TryGetBuildSnapshotDirectory(project.BuildId),
            [.. (project.SourceDrift?.Drifts ?? [])
                .Select(drift => new SourceFileDriftSnapshot(drift.FileRelativePath, ToSourceDrift(drift.Kind)))],
            project.BuildSnapshot?.MissingSourceFiles,
            project.BuildSnapshot?.Source == BuildSnapshotSource.Unknown);

    /// <summary>An unknown kind is resolved toward "could not be compared" (drift is never silently converted to normal).</summary>
    private static SourceDrift ToSourceDrift(SourceDriftKind kind) => kind switch
    {
        SourceDriftKind.Modified => SourceDrift.Modified,
        SourceDriftKind.Unverifiable => SourceDrift.Unverifiable,
        _ => SourceDrift.Unreadable,
    };

    private ObservationTickSnapshot CopyTick(ObservationTickUpdate update)
    {
        // The copying side decides the limit on the amount of scanning. Files with no movement since the previously processed tick
        // are discarded by the update rules anyway, so their statements are not copied (ObservationRunStore has the rules themselves).
        // When a statement is hit, the last hit of its file is also the same tick, so the last hit of the file can be used for the decision.
        var previousTickSeq = _runs.FindLastProcessedTickSeq(update.RunId);
        var projects = new List<ProjectActivitySnapshot>();

        // The derived state (differences of Latest Recorded Values, Held, Waited Statements) is carried by the activity per project. Only losses arrive separately, with the same BuildId as the activity.
        var losses = update.Losses
            .GroupBy(loss => loss.BuildId)
            .ToDictionary(group => group.Key, group => group.Sum(loss => loss.Count));

        foreach (var activity in update.EnumerateProjectActivities())
        {
            var files = new List<FileActivitySnapshot>();

            foreach (var (fileIndex, fileLastHitSeq) in activity.EnumerateFiles())
            {
                IReadOnlyList<StatementHitSnapshot> statements = fileLastHitSeq > previousTickSeq
                    ? [.. activity.EnumerateStatements(fileIndex)
                        .Select(statement => new StatementHitSnapshot(statement.StatementId, statement.LastHitSeq))]
                    : [];

                files.Add(new FileActivitySnapshot(fileIndex, fileLastHitSeq, statements));
            }

            projects.Add(new ProjectActivitySnapshot(
                activity.BuildId,
                activity.ProjectName,
                activity.InstrumentationMap,
                files,
                activity.LatestTraceValueChanges,
                activity.Held,
                activity.Waited,
                losses.GetValueOrDefault(activity.BuildId, 0L)));
        }

        var usage = _runs.IsUsageDue(update.RunId, update.Timestamp)
            ? new UsageReading(_debuggerHost.GetProcess(update.RunId)?.CaptureUsage())
            : null;

        return new ObservationTickSnapshot(
            update.RunId, update.ProcessId, update.RunStartedAt, update.TickSeq, update.Timestamp, projects, update.Unrecorded, usage);
    }

    /// <summary>Where the source is when a project is created because a tick arrived first. Provisional if Observation does not have it either (filled in by registration).</summary>
    private ProjectSourceSnapshot FindProjectSource(Guid runId, Guid buildId)
    {
        var project = _debuggerHost.GetProject(runId, buildId);

        return project is null ? ProjectSourceSnapshot.Unknown : CopySource(project);
    }
}
