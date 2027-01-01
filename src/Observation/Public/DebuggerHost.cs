using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Observation.Public.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Public;

/// <summary>The public entry point of the RealtimeDebugger API.</summary>
/// <remarks>
/// The same API handles both the self-contained mode for standalone use and the mode that runs on an existing DI container.
/// </remarks>
public sealed class DebuggerHost : IAsyncDisposable
{
    private readonly ILogger<DebuggerHost> _log;
    private readonly DebuggerRuntimeOrchestrator _runtimeOrchestrator;
    private readonly BuildSnapshotStore _buildSnapshotStore;
    private readonly IServiceProvider? _serviceProvider;
    private readonly bool _ownsServiceProvider;
    private readonly ObservationTickEventRelay _observationTickCallback;

    public DebuggerHost(DebuggerHostOptions? options = null)
    {
        options ??= new DebuggerHostOptions();

        var services = new ServiceCollection();
        // Registers the instance directly (no copying per property, because it causes missed propagation when an option is added).
        services.AddRealtimeDebugger(options);

        _serviceProvider = services.BuildServiceProvider();
        _ownsServiceProvider = true;

        _log = _serviceProvider.GetRequiredService<ILogger<DebuggerHost>>();
        _runtimeOrchestrator = _serviceProvider.GetRequiredService<DebuggerRuntimeOrchestrator>();
        _buildSnapshotStore = _serviceProvider.GetRequiredService<BuildSnapshotStore>();
        _observationTickCallback = new ObservationTickEventRelay(this);

        SubscribeToOrchestrator();
    }

    internal DebuggerHost(
        DebuggerRuntimeOrchestrator runtimeOrchestrator,
        BuildSnapshotStore buildSnapshotStore,
        ILogger<DebuggerHost> logger)
    {
        _runtimeOrchestrator = runtimeOrchestrator;
        _buildSnapshotStore = buildSnapshotStore;
        _log = logger;
        _ownsServiceProvider = false;
        _observationTickCallback = new ObservationTickEventRelay(this);

        SubscribeToOrchestrator();
    }

    /// <summary>Raised after registration of the process information completes.</summary>
    public event Action<ProcessConnectedEventArgs>? ProcessConnected;

    /// <summary>Raised after a process registration is removed due to a disconnection.</summary>
    public event Action<ProcessTerminatedEventArgs>? ProcessTerminated;

    /// <summary>Raised when the unified observation result of 1 process × 1 tick is received.</summary>
    public event Action<ObservationTickUpdate>? ObservationTickReceived;

    /// <summary>Raised when the debuggee has finished applying the configuration and the applied report (the applied revision and the compile results of the Watch Expressions) arrives, per build.</summary>
    public event Action<ObservationConfigurationAppliedReport>? ObservationConfigurationAppliedReported;

    /// <summary>Raised when the binding results per entry (bound / unbound / invalid) of tying a configuration to a project × build are determined.</summary>
    /// <remarks>The judgment is made when the send payload is materialized, and completed delivery is not guaranteed. Judging the same build and the same observation configuration again does not raise it twice.</remarks>
    public event Action<ObservationConfigurationBindingReport>? ObservationConfigurationBindingReported;

    /// <summary>The configuration (intent) changed. Passes the snapshot of the registry (Revision + Observation Configuration). The Binding Report and the Applied Report arrive in separate events.</summary>
    public event Action<ObservationConfigurationSnapshot>? ObservationConfigurationChanged;

    /// <summary>The persistence state (last failure) of the Configuration Snapshot File changed. Raised both when a write failure is recorded and when the next success clears it.</summary>
    /// <remarks>Writing runs asynchronously, debounced after a change, so a failure does not appear in the response of <see cref="ObservationConfigurationChanged"/>. A read failure at startup occurs before subscription, so get it with <see cref="GetObservationConfiguration"/>.</remarks>
    public event Action<ObservationConfigurationPersistenceState>? ObservationConfigurationPersistenceStateChanged;

    /// <summary>One report by the debugger about itself (the kinds are <see cref="NoticeKind"/>, such as rejection of a configuration operation or of a registration) was issued. Get those before subscription with <see cref="GetNotices"/>.</summary>
    public event Action<Notice>? NoticeReported;

    /// <summary>One `Screenshot Coverage` (capture state of run × project) changed. Get those before subscription with <see cref="ScreenshotCoverage"/>.</summary>
    /// <remarks>The binding of `Screenshot` appears here (not in <see cref="ObservationConfigurationBindingReported"/>, which is per build, because the debugger itself is what realizes it).</remarks>
    public event Action<ScreenshotCoverageChanged>? ScreenshotCoverageChanged;

    /// <summary>Whether the screen can be captured (<see cref="ScreenshotCaptureAvailability"/>) changed (the capture worker stopped with an exception).</summary>
    public event Action? ScreenshotCaptureAvailabilityChanged;

    /// <summary>The number of loaded Recordings changed (one was loaded or released).</summary>
    public event Action<OpenedRecordingUsage>? OpenedRecordingUsageChanged;

    /// <summary>
    /// The set of saved Recordings changed through this debugger: a Freeze completed (from the UI or the Control API) or a Recording was deleted.
    /// Carries no content; list again with <see cref="GetRecordingsAsync"/>. A folder added or removed outside the debugger is not told.
    /// </summary>
    public event Action? RecordingsChanged;

    /// <summary>A stop request was received (<c>POST /api/shutdown</c> of the Control API, or <see cref="RequestShutdown"/>). The subscriber (host) does the stopping; the debugger itself does not stop.</summary>
    /// <remarks>If there is no subscriber, the request is rejected (501 from the Control API. A host with no way to stop does not return acceptance). For the Control API, it is raised after the response has been returned.</remarks>
    public event Action? ShutdownRequested
    {
        // Whether there is a subscriber decides acceptance, so this attaches directly to the orchestrator's event instead of relaying.
        add => _runtimeOrchestrator.ShutdownRequested += value;
        remove => _runtimeOrchestrator.ShutdownRequested -= value;
    }

    /// <summary>Requests a stop ("Stop" on the screen. The same request as <c>POST /api/shutdown</c> of the Control API).</summary>
    /// <returns>true if there is a subscriber (a host with a way to stop) and the request was passed. If not, does nothing and returns false.</returns>
    public bool RequestShutdown()
    {
        if (!_runtimeOrchestrator.AcceptsShutdownRequest)
        {
            return false;
        }

        _runtimeOrchestrator.RequestShutdown("the host application");
        return true;
    }

    private void SubscribeToOrchestrator()
    {
        _runtimeOrchestrator.ProcessConnected += OnProcessConnected;
        _runtimeOrchestrator.ProcessTerminated += OnProcessTerminated;
        _runtimeOrchestrator.ObservationConfigurationAppliedReported += OnObservationConfigurationAppliedReported;
        _runtimeOrchestrator.ObservationConfigurationBindingReported += OnObservationConfigurationBindingReported;
        _runtimeOrchestrator.ObservationConfigurationChanged += OnObservationConfigurationChanged;
        _runtimeOrchestrator.ObservationConfigurationPersistenceStateChanged += OnObservationConfigurationPersistenceStateChanged;
        _runtimeOrchestrator.NoticeReported += OnNoticeReported;
        _runtimeOrchestrator.ScreenshotCoverageChanged += OnScreenshotCoverageChanged;
        _runtimeOrchestrator.ScreenshotCaptureAvailabilityChanged += OnScreenshotCaptureAvailabilityChanged;
        _runtimeOrchestrator.OpenedRecordingUsageChanged += OnOpenedRecordingUsageChanged;
        _runtimeOrchestrator.RecordingsChanged += OnRecordingsChanged;
        _runtimeOrchestrator.SetObservationTickCallback(_observationTickCallback);
    }

    // Exceptions from user callbacks are turned into warning logs here (the nearest layer) and never propagate to the internal receive and delivery processing.

    private void OnProcessConnected(ProcessConnectedEventArgs args)
        => SafeEventRaiser.Raise(_log, () => ProcessConnected?.Invoke(args),
            "ProcessConnected subscriber failed: PID={ProcessId}", args.ProcessId);

    private void OnProcessTerminated(ProcessTerminatedEventArgs args)
        => SafeEventRaiser.Raise(_log, () => ProcessTerminated?.Invoke(args),
            "ProcessTerminated subscriber failed: PID={ProcessId}", args.ProcessId);

    private void OnObservationConfigurationAppliedReported(ObservationConfigurationAppliedReport report)
        => SafeEventRaiser.Raise(_log, () => ObservationConfigurationAppliedReported?.Invoke(report),
            "ObservationConfigurationAppliedReported subscriber failed: RunId={RunId}, BuildId={BuildId}", report.RunId, report.BuildId);

    private void OnObservationConfigurationBindingReported(ObservationConfigurationBindingReport report)
        => SafeEventRaiser.Raise(_log, () => ObservationConfigurationBindingReported?.Invoke(report),
            "ObservationConfigurationBindingReported subscriber failed: Kind={ObservationConfigurationKind}, Project={ProjectStableKey}", report.ObservationConfigurationKind, report.ProjectStableKey);

    private void OnObservationConfigurationChanged(ObservationConfigurationSnapshot snapshot)
        => SafeEventRaiser.Raise(_log, () => ObservationConfigurationChanged?.Invoke(snapshot),
            "ObservationConfigurationChanged subscriber failed: Revision={Revision}", snapshot.Revision);

    private void OnObservationConfigurationPersistenceStateChanged(ObservationConfigurationPersistenceState state)
        => SafeEventRaiser.Raise(_log, () => ObservationConfigurationPersistenceStateChanged?.Invoke(state),
            "ObservationConfigurationPersistenceStateChanged subscriber failed: {DirectoryPath}", state.DirectoryPath);

    private void OnNoticeReported(Notice notice)
        => SafeEventRaiser.Raise(_log, () => NoticeReported?.Invoke(notice),
            "NoticeReported subscriber failed: Sequence={Sequence}, Kind={Kind}", notice.Sequence, notice.Kind);

    private void OnRecordingsChanged()
        => SafeEventRaiser.Raise(_log, () => RecordingsChanged?.Invoke(), "RecordingsChanged subscriber failed");

    private void OnOpenedRecordingUsageChanged(OpenedRecordingUsage usage)
        => SafeEventRaiser.Raise(_log, () => OpenedRecordingUsageChanged?.Invoke(usage),
            "OpenedRecordingUsageChanged subscriber failed: Count={Count}, Limit={Limit}", usage.Count, usage.Limit);

    private void OnScreenshotCaptureAvailabilityChanged()
        => SafeEventRaiser.Raise(_log, () => ScreenshotCaptureAvailabilityChanged?.Invoke(), "ScreenshotCaptureAvailabilityChanged subscriber failed");

    private void OnScreenshotCoverageChanged(ScreenshotCoverageChanged change)
        => SafeEventRaiser.Raise(_log, () => ScreenshotCoverageChanged?.Invoke(change),
            "ScreenshotCoverageChanged subscriber failed: RunId={RunId}, ProjectStableKey={ProjectStableKey}",
            change.Key.RunId, change.Key.ProjectStableKey);

    // Public API relays: they hold no decisions, so they are written as one expression-bodied line (coding-standards.md「メソッド本体の書き方」).

    public Task StartAsync(CancellationToken cancellationToken = default) => _runtimeOrchestrator.StartAsync(cancellationToken);

    /// <summary>Stops. ct is used only to abort the graceful wait (moving to the forced disposal stage); the stop always completes and never throws OperationCanceledException.</summary>
    public Task StopAsync(CancellationToken cancellationToken = default) => _runtimeOrchestrator.StopAsync(cancellationToken);

    /// <summary>Freeze: materializes the ring contents of both layers of the Flight Recorder (Activity Diff of Layer 1 / Trace Tick Record of Layer 2) into `.rtd/recordings/` as a Recording.</summary>
    /// <remarks>It is a copy, not a stop (neither the debuggee's execution nor later recording stops). Returns the storage location of the created Recording and a copy of its index (null if there is no output location. <see cref="RtdRoot"/>).</remarks>
    public Task<FreezeResult?> FreezeAsync(string? note = null, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.FreezeAsync(note, cancellationToken);

    /// <summary>List of Recordings (index of `recording-info.json`). Recordings without a completion marker or broken ones are not listed. Empty if there is no output location (<see cref="RtdRoot"/>).</summary>
    public Task<RecordingList> GetRecordingsAsync(CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.GetRecordingsAsync(cancellationToken);

    /// <summary>
    /// Deletes one saved Recording by the id the list gives. A loaded Recording and the one being written are not deleted, and the result says which.
    /// Only a folder directly under `recordings/` is deleted. It cannot be undone.
    /// </summary>
    public Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.DeleteRecordingAsync(recordingId, cancellationToken);

    /// <summary>The first and the last `Screenshot` of a Recording, small, read without opening it (for telling Recordings apart in the list). null if it carries no image or cannot be read.</summary>
    public Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.GetRecordingPreviewAsync(recordingId, cancellationToken);

    /// <summary>Opens a Recording as read-only history and returns a lease. null if it is absent, unreadable, or at the limit on the number (<see cref="DebuggerHostOptions.OpenedRecordingLimit"/>. <see cref="GetOpenedRecordingUsage"/> tells whether the limit is reached).</summary>
    /// <remarks>The same Recording is loaded once no matter how many readers open it, and is released when the last lease is returned. An opened Recording is read through the same 2 read ports as live (tick range, tick T). The recording id is <see cref="RecordingSummary.RecordingId"/> in the list.</remarks>
    public Task<OpenedRecordingLease?> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.OpenRecordingAsync(recordingId, cancellationToken);

    /// <summary>The number of loaded Recordings and the limit (state of the whole debugger). Changes are known from <see cref="OpenedRecordingUsageChanged"/>.</summary>
    public OpenedRecordingUsage GetOpenedRecordingUsage() => _runtimeOrchestrator.GetOpenedRecordingUsage();

    /// <summary>Layer 2 history of an opened Recording for run × project × tick range. null if the Recording with the given id is not open, or there is no such run / project.</summary>
    public TraceTickHistory? CaptureTraceTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _runtimeOrchestrator.CaptureTraceTickHistory(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>Layer 1 history (sequence of Activity Diffs) of an opened Recording for run × project × tick range. The semantics of the boundaries are the same as live.</summary>
    public ActivityTickHistory? CaptureActivityTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _runtimeOrchestrator.CaptureActivityTickHistory(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>Observation Snapshot of an opened Recording at tick T (accumulation of both layers + the record of T). null if T is before the window of the Recording.</summary>
    public ObservationSnapshot? CaptureObservationSnapshot(string recordingId, Guid runId, Guid buildId, ulong tickSeq)
        => _runtimeOrchestrator.CaptureObservationSnapshot(recordingId, runId, buildId, tickSeq);

    /// <summary>Coordinate system of run × project of an opened Recording (Map and storage location of the bundled Build Snapshot). null if the Recording with the given id is not open, or there is no such run / project (its restoration was skipped).</summary>
    /// <remarks>If not bundled, the Map and the storage location are null (it is a self-contained artifact, so it does not fall back to the current disk). This is the only source of the coordinate system for the UI store.</remarks>
    public OpenedRecordingProject? GetRecordingProject(string recordingId, Guid runId, Guid buildId)
        => _runtimeOrchestrator.GetRecordingProject(recordingId, runId, buildId);

    /// <summary>Whether the per-run file (Execution Node) could be read for a run of an opened Recording. null if the Recording with the given id is not open, or there is no such run.</summary>
    public OpenedRecordingRun? GetRecordingRun(string recordingId, Guid runId) => _runtimeOrchestrator.GetRecordingRun(recordingId, runId);

    /// <summary>Takes the Layer 2 history (sequence of Trace Tick Records) for run × project × tick range out of the Flight Recorder window as an immutable snapshot.</summary>
    /// <remarks>
    /// The target is named by the identity of observation facts (run id + BuildId). To look up by name (ProjectStableKey), choose the BuildId from the project list of <see cref="GetProcess"/>. null if the run is not registered, has ended, or does not have that build.
    /// Read the range that could not be returned from the boundaries of the result (RetainedFromTickSeq / LatestObservedTickSeq). The window size is <see cref="FlightRecorderRetention"/>.
    /// </remarks>
    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _runtimeOrchestrator.CaptureTraceTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>From the node numbers of trace events (hits, waits), returns the Execution Nodes needed to follow the parents all the way, in order of number (parents first). Numbers not in the table are not returned. Empty if there is no such run.</summary>
    /// <remarks>Collected in the same way as `executionNodes` of the Control API. Includes nodes of other projects.</remarks>
    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(Guid runId, IEnumerable<long> nodeIds)
        => _runtimeOrchestrator.GetExecutionNodes(runId)?.CollectWithAncestors(nodeIds) ?? [];

    /// <summary>Returns the Execution Nodes of a run of an opened Recording, collected in the same way as live. Empty if the Recording with the given id is not open, or there is no such run.</summary>
    public IReadOnlyList<ExecutionNodeEntry> CollectExecutionNodes(string recordingId, Guid runId, IEnumerable<long> nodeIds)
        => _runtimeOrchestrator.GetExecutionNodes(recordingId, runId)?.CollectWithAncestors(nodeIds) ?? [];

    /// <summary>Takes the Layer 1 history (sequence of Activity Diffs) of run × project for a tick range out of the Flight Recorder window (read port for the Timeline and AI). null if there is no window (run ended, registration removed).</summary>
    /// <remarks>Diffs are returned as is (aggregation such as activity amount is the reader's projection). The range that could not be returned is expressed by the boundaries at the head and the tail.</remarks>
    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _runtimeOrchestrator.CaptureActivityTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>Builds the Observation Snapshot of run × project at tick T (accumulation of both layers + the record of T) (read port for seeking). null if there is no window, and also null if T is before the window.</summary>
    /// <remarks>Same semantics as what a live tick carries to the UI store. If T is after the latest tick, the snapshot equals the current accumulation.</remarks>
    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq)
        => _runtimeOrchestrator.CaptureObservationSnapshot(runId, buildId, tickSeq);

    /// <summary>Screen of a run of an opened Recording at tick T (as-of). When it cannot be returned, <see cref="ScreenshotAsOf.Status"/> has the reason.</summary>
    public ScreenshotAsOf GetScreenshotAt(string recordingId, Guid runId, ulong tickSeq)
        => _runtimeOrchestrator.GetScreenshotAt(recordingId, runId, tickSeq);

    /// <summary>`Screenshot History` (thumbnails and coverage rows) of an opened Recording for run × tick range. null if there is no history.</summary>
    public ScreenshotHistory? GetScreenshotHistory(string recordingId, Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => _runtimeOrchestrator.GetScreenshotHistory(recordingId, runId, fromTickSeq, toTickSeq);

    /// <summary>Takes the screen of a run at tick T (as-of) out of the session's rolling storage. When it cannot be returned, <see cref="ScreenshotAsOf.Status"/> has the reason.</summary>
    /// <remarks>
    /// `Screenshot` is in the run dimension (the screen belongs to the process), so no project is named.
    /// as-of holds only within the ranges of `Screenshot Coverage`; outside them it is "unknown" (`NotCovered`).
    /// </remarks>
    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq)
        => _runtimeOrchestrator.GetScreenshotAt(runId, tickSeq);

    /// <summary>Takes the `Screenshot History` for run × tick range out of the session's rolling storage (read port for the `Plugin Track`). null if there is no history.</summary>
    /// <remarks>Returns thumbnails, not full size (drawing the track does not need full size). Images are returned as bytes, and the UI does not touch file paths.</remarks>
    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => _runtimeOrchestrator.GetScreenshotHistory(runId, fromTickSeq, toTickSeq);

    /// <summary>Retention window of the Flight Recorder (number of ticks, memory limit of each layer). The authority for the numbers when the UI shows "for anything earlier, see the session files" (not duplicated on the UI side).</summary>
    public FlightRecorderRetention FlightRecorderRetention => _runtimeOrchestrator.FlightRecorderRetention;

    public IEnumerable<ObservedProcess> GetProcesses() => _runtimeOrchestrator.GetProcesses();

    /// <summary>Looks up a connected process by run id. null for a run that has ended (viewing after a run ends is served by the UI's snapshot and Recordings).</summary>
    public ObservedProcess? GetProcess(Guid runId) => _runtimeOrchestrator.GetProcess(runId);

    public ObservedProject? GetProject(Guid runId, Guid buildId) => _runtimeOrchestrator.GetProject(runId, buildId);

    /// <summary>Storage location of an imported Build Snapshot (build-time source + Map). null if not imported or output is disabled (RtdRootPath not set).</summary>
    /// <remarks>The authority for "the code at that time" (recording.md「ビルドスナップショット」). Readers read source-snapshot/ under it. Observation holds the knowledge of the layout, and readers use only the returned path.</remarks>
    public string? TryGetBuildSnapshotDirectory(Guid buildId) => _buildSnapshotStore.TryGetBuildDirectory(buildId);

    /// <summary>The current configuration (intent), and the latest Binding Reports and Applied Reports for the connected builds. The state can be restored from this read port alone.</summary>
    public ObservationConfigurationView GetObservationConfiguration() => _runtimeOrchestrator.GetObservationConfiguration();

    /// <summary>Returns the most recent Notices (<see cref="NoticeRetentionCount"/> for the lifetime of the debugger) in ascending order of Sequence. Can be narrowed to only those after <paramref name="afterSequence"/> (incremental fetch).</summary>
    public IReadOnlyList<Notice> GetNotices(long afterSequence = 0) => _runtimeOrchestrator.GetNotices(afterSequence);

    /// <summary>Number of Notices retained. The authority for the number, so that the copy in the UI store uses the same limit (not duplicated on the UI side).</summary>
    public int NoticeRetentionCount => _runtimeOrchestrator.NoticeRetentionCount;

    /// <summary>Access Token of this startup. The value the Control API requires; the host in the same process uses it for the UI endpoint check. Does not change after startup.</summary>
    /// <remarks>A secret value. Never output it to logs, the screen or Control API responses. Other processes read it from the file in the storage location (<c>AccessToken.FilePath</c>).</remarks>
    public string AccessToken => _runtimeOrchestrator.AccessToken;

    /// <summary>Whether the output location (`.rtd/`) exists. If not, configuration persistence, session output, Freeze and the Recording list are all disabled, and only the API can be used. Does not change after startup.</summary>
    public RtdRootState RtdRoot => _runtimeOrchestrator.RtdRoot;

    /// <summary>Whole replacement of an Observation Set (an idempotent declaration. Created if absent). Returns the Acceptance Result (input validation, binding of all connected builds, Revision) synchronously.</summary>
    /// <remarks>
    /// A row without an anchor (<see cref="ObservationSetRow.Anchor"/>) is given one from a connected build, and is rejected if that is not possible.
    /// </remarks>
    public Task<ObservationConfigurationAcceptance> PutObservationSetAsync(ObservationSet set, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.PutObservationSetAsync(set, cancellationToken);

    /// <summary>Creates an empty set (entry point for the screen). The id is made from the name, with a number added on collision.</summary>
    public Task<ObservationConfigurationAcceptance> CreateObservationSetAsync(string name, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.CreateObservationSetAsync(name, cancellationToken);

    /// <summary>Changes only the name (the id does not change). An empty name is rejected.</summary>
    public Task<ObservationConfigurationAcceptance> RenameObservationSetAsync(string setId, string name, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.RenameObservationSetAsync(setId, name, cancellationToken);

    /// <summary>Changes only the note (removed if empty). EntryNotFound for an id that does not exist.</summary>
    public Task<ObservationConfigurationAcceptance> SetObservationSetNoteAsync(string setId, string? note, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.SetObservationSetNoteAsync(setId, note, cancellationToken);

    /// <summary>Removes the set together with its rows. EntryNotFound for an id that does not exist. The set of <see cref="ObservationSet.DefaultId"/> is not removed and goes back to empty. When the current set is removed, <see cref="ObservationSet.DefaultId"/> becomes the current set.</summary>
    public Task<ObservationConfigurationAcceptance> RemoveObservationSetAsync(string setId, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.RemoveObservationSetAsync(setId, cancellationToken);

    /// <summary>Switches the current set (only rows of the current set are in effect. Waits that were only in the previous set are released). EntryNotFound for an id that does not exist.</summary>
    public Task<ObservationConfigurationAcceptance> SetCurrentObservationSetAsync(string setId, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.SetCurrentObservationSetAsync(setId, cancellationToken);

    /// <summary>Replaces the row with the same project and statement if there is one, and otherwise adds it at the end.</summary>
    /// <remarks>EntryNotFound if the set does not exist (the set of <see cref="ObservationSet.DefaultId"/> always exists).</remarks>
    public Task<ObservationConfigurationAcceptance> PutObservationSetRowAsync(string setId, ObservationSetRow row, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.PutObservationSetRowAsync(setId, row, cancellationToken);

    /// <summary>For an infinite wait, this is a Resume. EntryNotFound for a row that does not exist.</summary>
    public Task<ObservationConfigurationAcceptance> RemoveObservationSetRowAsync(string setId, string projectStableKey, int statementId, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.RemoveObservationSetRowAsync(setId, projectStableKey, statementId, cancellationToken);

    /// <summary>An update where no other operation comes between the read and the write.</summary>
    /// <param name="update">From the current row (null if none) to the next row. null removes the row.</param>
    public Task<ObservationConfigurationAcceptance> UpdateObservationSetRowAsync(string setId, string projectStableKey, int statementId, Func<ObservationSetRow?, ObservationSetRow?> update, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.UpdateObservationSetRowAsync(setId, projectStableKey, statementId, update, cancellationToken);

    /// <summary>Places a `Screenshot` (replaces it if the project already has one). It is the intent "capture the screen of the run that runs this project", and nothing is sent to the debuggee.</summary>
    /// <remarks>The judgment appears not in the Acceptance Result but in <see cref="ScreenshotCoverage"/>, per run.</remarks>
    public Task<ObservationConfigurationAcceptance> PutScreenshotAsync(ScreenshotEntry entry, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.PutScreenshotAsync(entry, cancellationToken);

    /// <summary>Removes a `Screenshot` (stops the capture). EntryNotFound if the project does not have one.</summary>
    public Task<ObservationConfigurationAcceptance> RemoveScreenshotAsync(string projectStableKey, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.RemoveScreenshotAsync(projectStableKey, cancellationToken);

    /// <summary>Whether this debugger can capture the screen (lamp). If it cannot, capture does not start even with the intent of a `Screenshot` (changes: <see cref="ScreenshotCaptureAvailabilityChanged"/>).</summary>
    public ScreenshotCaptureAvailability ScreenshotCaptureAvailability => _runtimeOrchestrator.ScreenshotCaptureAvailability;

    /// <summary>Current value of `Screenshot Coverage` per run × project. Those before subscription can also be obtained here.</summary>
    public IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> ScreenshotCoverage => _runtimeOrchestrator.ScreenshotCoverage;

    /// <summary>List of the top-level windows that exist now (material for building the selector of a `window` target of `Screenshot`).</summary>
    /// <remarks>Not an observation fact but a query to the OS on the spot. Empty in an environment without the capture port (other than Windows). The UI input field and `GET /api/windows` of the Control API both read this.</remarks>
    public IReadOnlyList<TopLevelWindow> ListWindows() => _runtimeOrchestrator.ListWindows();

    /// <summary>Captures only one image of a candidate `Screenshot` target, resolving the target the same way as the actual capture (preview in the UI popover for choosing a target).</summary>
    /// <remarks>Not an observation fact, and kept nowhere. Captured off the caller's thread, and the wait for the first image is up to 1 second. Not exposed in the Control API (a window of another application is captured only when a person chose it in the popover).</remarks>
    public Task<ScreenshotPreview> PreviewScreenshotAsync(ScreenshotTarget target, CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.PreviewScreenshotAsync(target, cancellationToken);

    /// <summary>Sends an InspectRequest that evaluates an expression once against the Trace Values captured by the latest TraceHit, and waits for the InspectResponse.</summary>
    /// <remarks>
    /// The target is named by the identity of observation facts (run id + BuildId + statementId). A failure to resolve (the run is not registered, has ended, or does not have that build) and a disconnection before the response are returned
    /// not as exceptions but in Status of the response (RunNotFound / ProjectNotFound / Disconnected). There is no timeout. To avoid waiting too long for the response, pass CancellationTokenSource(timeout) as cancellationToken.
    /// extent is how much of the value to copy (omitted numbers are the Inspect defaults). steps is the step limit (<see cref="ControlApi.InspectCommandRequest.Steps"/>). A number out of range is an ArgumentOutOfRangeException.
    /// </remarks>
    public Task<InspectResponse> InspectTraceValueAsync(
        Guid runId,
        Guid buildId,
        int statementId,
        string expression,
        TraceValueExtent? extent = null,
        int? steps = null,
        CancellationToken cancellationToken = default)
        => _runtimeOrchestrator.InspectTraceValueAsync(runId, buildId, statementId, expression, extent, steps, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _runtimeOrchestrator.ProcessConnected -= OnProcessConnected;
        _runtimeOrchestrator.ProcessTerminated -= OnProcessTerminated;
        _runtimeOrchestrator.ObservationConfigurationAppliedReported -= OnObservationConfigurationAppliedReported;
        _runtimeOrchestrator.ObservationConfigurationBindingReported -= OnObservationConfigurationBindingReported;
        _runtimeOrchestrator.ObservationConfigurationChanged -= OnObservationConfigurationChanged;
        _runtimeOrchestrator.ObservationConfigurationPersistenceStateChanged -= OnObservationConfigurationPersistenceStateChanged;
        _runtimeOrchestrator.NoticeReported -= OnNoticeReported;
        _runtimeOrchestrator.ScreenshotCoverageChanged -= OnScreenshotCoverageChanged;
        _runtimeOrchestrator.ScreenshotCaptureAvailabilityChanged -= OnScreenshotCaptureAvailabilityChanged;
        _runtimeOrchestrator.OpenedRecordingUsageChanged -= OnOpenedRecordingUsageChanged;
        _runtimeOrchestrator.RecordingsChanged -= OnRecordingsChanged;
        _runtimeOrchestrator.SetObservationTickCallback(null);

        try
        {
            await _runtimeOrchestrator.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to dispose debugger runtime orchestrator during debugger client shutdown");
        }

        if (_ownsServiceProvider && _serviceProvider != null)
        {
            try
            {
                if (_serviceProvider is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else if (_serviceProvider is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to dispose service provider during debugger client shutdown");
                // Shutdown processing is best-effort and must not drag the caller's shutdown into the failure.
            }
        }
    }

    /// <summary>Passes ticks delivered by the orchestrator to <see cref="ObservationTickReceived"/>.</summary>
    private sealed class ObservationTickEventRelay(DebuggerHost host) : IObservationTickCallback
    {
        private readonly DebuggerHost _host = host;

        public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
        {
            // An exception on the user side must not stop the tick consuming loop.
            SafeEventRaiser.Raise(_host._log, () => _host.ObservationTickReceived?.Invoke(observationTickUpdate),
                "ObservationTickReceived subscriber failed: PID={ProcessId}, TickSeq={TickSeq}", observationTickUpdate.ProcessId, observationTickUpdate.TickSeq);
        }
    }
}
