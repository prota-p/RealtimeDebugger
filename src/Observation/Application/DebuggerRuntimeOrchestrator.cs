using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Inspect;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Infrastructure.Messaging;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Observation.Public.Processes;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application;

/// <summary>The core of Observation, and the only thing DebuggerHost goes through. Holds the wiring of the public API's commands / queries and of received messages as a list (the mirror convention; details in layer-policies.md「アプリケーション層の構成ポリシー」).</summary>
internal sealed class DebuggerRuntimeOrchestrator(
    ILogger<DebuggerRuntimeOrchestrator> logger,
    ObservationTickPipeline observationTickPipeline,
    ProcessRegistrationService processRegistrationService,
    ObservationConfigurationService configurationService,
    ObservationConfigurationPersistence configurationPersistence,
    SessionRunManifestWriter sessionRunManifestWriter,
    ExecutionActivitySessionWriter executionActivitySessionWriter,
    TraceLogSessionWriter traceLogSessionWriter,
    ScreenshotCaptureWorker screenshotCaptureWorker,
    ScreenshotQueryService screenshotQueryService,
    TopLevelWindowQuery topLevelWindowQuery,
    InspectRequestService inspectRequestService,
    FlightRecorderFreezeService flightRecorderFreezeService,
    FlightRecorderQueryService flightRecorderQueryService,
    RecordingReadService recordingReadService,
    NoticeStore noticeStore,
    UnrecordedObservationReporter unrecordedObservationReporter,
    DebuggerHostOptions options,
    WebSocketMessageRouter router,
    KestrelWebSocketServer server) : IAsyncDisposable
{
    private readonly ILogger<DebuggerRuntimeOrchestrator> _log = logger;
    private readonly ObservationTickPipeline _observationTickPipeline = observationTickPipeline;
    private readonly ProcessRegistrationService _processRegistrationService = processRegistrationService;
    private readonly UnrecordedObservationReporter _unrecordedObservationReporter = unrecordedObservationReporter;
    private readonly ObservationConfigurationService _observationConfigurationService = configurationService;
    private readonly ObservationConfigurationPersistence _observationConfigurationPersistence = configurationPersistence;
    private readonly SessionRunManifestWriter _sessionRunManifestWriter = sessionRunManifestWriter;
    private readonly ExecutionActivitySessionWriter _executionActivitySessionWriter = executionActivitySessionWriter;
    private readonly TraceLogSessionWriter _traceLogSessionWriter = traceLogSessionWriter;
    private readonly ScreenshotCaptureWorker _screenshotCaptureWorker = screenshotCaptureWorker;
    private readonly ScreenshotQueryService _screenshotQueryService = screenshotQueryService;
    private readonly TopLevelWindowQuery _topLevelWindowQuery = topLevelWindowQuery;
    private readonly CompositeObservationTickCallback _observationTickCallback = new(logger, executionActivitySessionWriter, traceLogSessionWriter, screenshotCaptureWorker);
    private readonly InspectRequestService _inspectRequestService = inspectRequestService;
    private readonly FlightRecorderFreezeService _flightRecorderFreezeService = flightRecorderFreezeService;
    private readonly FlightRecorderQueryService _flightRecorderQueryService = flightRecorderQueryService;
    private readonly RecordingReadService _recordingReadService = recordingReadService;
    private readonly NoticeStore _noticeStore = noticeStore;
    private readonly DebuggerHostOptions _options = options;
    private readonly WebSocketMessageRouter _router = router;
    private readonly KestrelWebSocketServer _server = server;
    private bool _disposed;
    private bool _started;

    public event Action<ProcessConnectedEventArgs>? ProcessConnected;

    public event Action<ProcessTerminatedEventArgs>? ProcessTerminated;

    public event Action<Public.ObservationConfiguration.ObservationConfigurationAppliedReport>? ObservationConfigurationAppliedReported;

    public event Action<Public.ObservationConfiguration.ObservationConfigurationBindingReport>? ObservationConfigurationBindingReported;

    public event Action<ObservationConfigurationSnapshot>? ObservationConfigurationChanged;

    public event Action<ObservationConfigurationPersistenceState>? ObservationConfigurationPersistenceStateChanged;

    public event Action<Notice>? NoticeReported;

    public event Action<ScreenshotCoverageChanged>? ScreenshotCoverageChanged;

    /// <summary>Whether the screen can be captured (a lamp) changed.</summary>
    public event Action? ScreenshotCaptureAvailabilityChanged;

    public event Action<OpenedRecordingUsage>? OpenedRecordingUsageChanged;

    /// <summary>The set of saved Recordings changed through this debugger (a Freeze completed, or one was deleted). Carries no content: the reader lists again.</summary>
    public event Action? RecordingsChanged;

    public event Action? ShutdownRequested;

    /// <summary>Access Token of this launch (the value the Control API requires).</summary>
    public string AccessToken => _server.AccessToken;

    /// <summary>Whether there is a subscriber that accepts shutdown requests (a host that knows how to stop).</summary>
    public bool AcceptsShutdownRequest => ShutdownRequested != null;

    /// <summary>Passes a shutdown request to the subscriber. The subscriber (host) does the stopping; this does not stop anything.</summary>
    /// <param name="origin">Where the request came from (written to the log, such as "the Control API").</param>
    public void RequestShutdown(string origin)
    {
        _log.LogInformation("Shutdown requested through {Origin}", origin);
        SafeEventRaiser.Raise(_log, () => ShutdownRequested?.Invoke(), "ShutdownRequested subscriber failed");
    }

    // Command / query relays: they make no judgments, so write them as one expression-bodied line (coding-standards.md「メソッド本体の書き方」).

    public void SetObservationTickCallback(IObservationTickCallback? callback)
        => _observationTickCallback.ExternalCallback = callback;

    public IReadOnlyDictionary<ScreenshotCoverageKey, ScreenshotCoverage> ScreenshotCoverage => _screenshotCaptureWorker.Coverage;

    public ScreenshotCaptureAvailability ScreenshotCaptureAvailability => _screenshotCaptureWorker.Availability;

    public IReadOnlyList<TopLevelWindow> ListWindows() => _topLevelWindowQuery.ListWindows();

    /// <summary>Preview of a candidate target. A candidate that capturing would not open for any connected run answers "no window" without opening it (<see cref="ScreenshotCapturePlan.IsCapturable"/>).</summary>
    public Task<ScreenshotPreview> PreviewScreenshotAsync(ScreenshotTarget target, CancellationToken cancellationToken)
        => ScreenshotCapturePlan.IsCapturable(target, _processRegistrationService.GetProcesses())
            ? _topLevelWindowQuery.PreviewAsync(target, cancellationToken)
            : Task.FromResult(ScreenshotPreview.Failed(ScreenshotPreviewStatus.NoWindow));

    public ScreenshotAsOf GetScreenshotAt(Guid runId, ulong tickSeq)
        => _screenshotQueryService.GetScreenshotAt(runId, tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => _screenshotQueryService.GetScreenshotHistory(runId, fromTickSeq, toTickSeq);

    public ScreenshotAsOf GetScreenshotAt(string recordingId, Guid runId, ulong tickSeq)
        => _screenshotQueryService.GetScreenshotAt(_recordingReadService.GetScreenshotIndex(recordingId, runId), tickSeq);

    public ScreenshotHistory? GetScreenshotHistory(string recordingId, Guid runId, ulong fromTickSeq, ulong toTickSeq)
        => _screenshotQueryService.GetScreenshotHistory(_recordingReadService.GetScreenshotIndex(recordingId, runId), runId, fromTickSeq, toTickSeq);

    public ObservationConfigurationView GetObservationConfiguration() => _observationConfigurationService.GetView(_observationConfigurationPersistence.State);

    public IReadOnlyList<Notice> GetNotices(long afterSequence = 0) => _noticeStore.GetNotices(afterSequence);

    public int NoticeRetentionCount => _options.NoticeRetentionCount;

    public RtdRootState RtdRoot => RtdRootState.Resolve(_options);

    public Task<ObservationConfigurationAcceptance> PutObservationSetAsync(ObservationSet set, CancellationToken cancellationToken = default)
        => _observationConfigurationService.PutSetAsync(set, cancellationToken);

    public Task<ObservationConfigurationAcceptance> CreateObservationSetAsync(string name, CancellationToken cancellationToken = default)
        => _observationConfigurationService.CreateSetAsync(name, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RenameObservationSetAsync(string setId, string name, CancellationToken cancellationToken = default)
        => _observationConfigurationService.RenameSetAsync(setId, name, cancellationToken);

    public Task<ObservationConfigurationAcceptance> SetObservationSetNoteAsync(string setId, string? note, CancellationToken cancellationToken = default)
        => _observationConfigurationService.SetSetNoteAsync(setId, note, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RemoveObservationSetAsync(string setId, CancellationToken cancellationToken = default)
        => _observationConfigurationService.RemoveSetAsync(setId, cancellationToken);

    public Task<ObservationConfigurationAcceptance> SetCurrentObservationSetAsync(string setId, CancellationToken cancellationToken = default)
        => _observationConfigurationService.SetCurrentSetAsync(setId, cancellationToken);

    public Task<ObservationConfigurationAcceptance> PutObservationSetRowAsync(string setId, ObservationSetRow row, CancellationToken cancellationToken = default)
        => _observationConfigurationService.PutRowAsync(setId, row, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RemoveObservationSetRowAsync(string setId, string projectStableKey, int statementId, CancellationToken cancellationToken = default)
        => _observationConfigurationService.RemoveRowAsync(setId, projectStableKey, statementId, cancellationToken);

    public Task<ObservationConfigurationAcceptance> UpdateObservationSetRowAsync(string setId, string projectStableKey, int statementId, Func<ObservationSetRow?, ObservationSetRow?> update, CancellationToken cancellationToken = default)
        => _observationConfigurationService.UpdateRowAsync(setId, projectStableKey, statementId, update, cancellationToken);

    public Task<ObservationConfigurationAcceptance> PutScreenshotAsync(ScreenshotEntry entry, CancellationToken cancellationToken = default)
        => _observationConfigurationService.PutScreenshotAsync(entry, cancellationToken);

    public Task<ObservationConfigurationAcceptance> RemoveScreenshotAsync(string projectStableKey, CancellationToken cancellationToken = default)
        => _observationConfigurationService.RemoveScreenshotAsync(projectStableKey, cancellationToken);

    public Task<InspectResponse> InspectTraceValueAsync(
        Guid runId,
        Guid buildId,
        int statementId,
        string expression,
        Public.Inspect.TraceValueExtent? extent = null,
        int? steps = null,
        CancellationToken cancellationToken = default)
        => _inspectRequestService.RequestInspectAsync(runId, buildId, statementId, expression, extent, steps, cancellationToken);

    /// <remarks>Every entrance of Freeze (the UI and the Control API) passes here, so the change is told from here and no entrance differs in who learns of it.</remarks>
    public async Task<FreezeResult?> FreezeAsync(string? note, CancellationToken cancellationToken = default)
    {
        var result = await _flightRecorderFreezeService.FreezeAsync(note, cancellationToken).ConfigureAwait(false);
        if (result is not null)
        {
            OnRecordingsChanged();
        }

        return result;
    }

    /// <remarks>The Recording being written now has no index yet and is listed as "unreadable", so it is reinterpreted as "being written" (<see cref="RecordingListWriting"/>).</remarks>
    public async Task<RecordingList> GetRecordingsAsync(CancellationToken cancellationToken = default)
    {
        var writingBefore = _flightRecorderFreezeService.WritingRecordingId;
        var list = await _recordingReadService.GetRecordingsAsync(cancellationToken).ConfigureAwait(false);
        return RecordingListWriting.Mark(list, writingBefore, _flightRecorderFreezeService.WritingRecordingId);
    }

    public async Task<RecordingDeleteResult> DeleteRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
    {
        var result = await _recordingReadService
            .DeleteRecordingAsync(recordingId, () => _flightRecorderFreezeService.WritingRecordingId, cancellationToken)
            .ConfigureAwait(false);
        if (result == RecordingDeleteResult.Deleted)
        {
            OnRecordingsChanged();
        }

        return result;
    }

    public Task<RecordingPreview?> GetRecordingPreviewAsync(string recordingId, CancellationToken cancellationToken = default)
        => _recordingReadService.GetRecordingPreviewAsync(recordingId, cancellationToken);

    public Task<OpenedRecordingLease?> OpenRecordingAsync(string recordingId, CancellationToken cancellationToken = default)
        => _recordingReadService.OpenRecordingAsync(recordingId, cancellationToken);

    public OpenedRecordingUsage GetOpenedRecordingUsage() => _recordingReadService.Usage;

    public ActivityTickHistory? CaptureActivityTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _recordingReadService.CaptureActivityTickHistory(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    public TraceTickHistory? CaptureTraceTickHistory(string recordingId, Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _recordingReadService.CaptureTraceTickHistory(recordingId, runId, buildId, fromTickSeq, toTickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(string recordingId, Guid runId, Guid buildId, ulong tickSeq)
        => _recordingReadService.CaptureObservationSnapshot(recordingId, runId, buildId, tickSeq);

    public OpenedRecordingProject? GetRecordingProject(string recordingId, Guid runId, Guid buildId)
        => _recordingReadService.GetRecordingProject(recordingId, runId, buildId);

    public OpenedRecordingRun? GetRecordingRun(string recordingId, Guid runId) => _recordingReadService.GetRecordingRun(recordingId, runId);

    /// <summary>The loaded Recordings, and what could not be read in them (`GET /api/recordings` of the Control API).</summary>
    internal IReadOnlyList<RecordingReadService.OpenedRecordingReport> ListOpenedRecordingReadReports() => _recordingReadService.ListOpenedReadReports();

    public TraceTickHistory? CaptureTraceTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _flightRecorderQueryService.CaptureTraceTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    public ActivityTickHistory? CaptureActivityTickHistory(Guid runId, Guid buildId, ulong fromTickSeq, ulong toTickSeq)
        => _flightRecorderQueryService.CaptureActivityTickHistory(runId, buildId, fromTickSeq, toTickSeq);

    internal (ActivityTickHistory Activity, TraceTickHistory Trace)? CaptureObservationRecords(
        Guid runId,
        Guid buildId,
        ulong fromTickSeq,
        ulong toTickSeq)
        => _flightRecorderQueryService.CaptureObservationRecords(runId, buildId, fromTickSeq, toTickSeq);

    /// <summary>Table of the Execution Nodes of the run (follow parents from the node number of a hit). null if there is no run.</summary>
    internal ExecutionNodeTable? GetExecutionNodes(Guid runId) => _flightRecorderQueryService.GetExecutionNodes(runId);

    /// <summary>Table of the Execution Nodes of a run in an opened Recording. null if the Recording is not open or there is no run.</summary>
    internal ExecutionNodeTable? GetExecutionNodes(string recordingId, Guid runId) => _recordingReadService.GetExecutionNodes(recordingId, runId);

    internal (ulong RetainedFromTickSeq, ulong LatestObservedTickSeq, ObservationSnapshot? Snapshot)? CaptureObservationSnapshotWithBoundary(
        Guid runId,
        Guid buildId,
        ulong tickSeq)
        => _flightRecorderQueryService.CaptureSnapshotWithBoundary(runId, buildId, tickSeq);

    public ObservationSnapshot? CaptureObservationSnapshot(Guid runId, Guid buildId, ulong tickSeq)
        => _flightRecorderQueryService.CaptureSnapshot(runId, buildId, tickSeq);

    /// <summary>Resolves what was named from outside (BuildId or ProjectStableKey) to the identity of the run's Execution Facts (BuildId). Shared by the read ports of the Control API and Inspect.</summary>
    internal ProjectResolution ResolveProject(Guid runId, string projectSpecifier)
        => ProjectResolution.Resolve(GetProcess(runId), projectSpecifier);

    /// <summary>Inspect response for when what was named could not be resolved (not sent to the debuggee).</summary>
    internal InspectResponse InspectResolutionFailure(ProjectResolutionStatus status, Guid runId, int statementId, string expression)
        => status == ProjectResolutionStatus.RunNotFound
            ? InspectResolutionFailureFactory.RunNotFound(runId, buildId: null, statementId, expression)
            : InspectResolutionFailureFactory.ProjectNotFound(runId, buildId: null, statementId, expression);

    public FlightRecorderRetention FlightRecorderRetention => _flightRecorderQueryService.Retention;

    public IEnumerable<ObservedProcess> GetProcesses() => _processRegistrationService.GetProcesses();

    public ObservedProcess? GetProcess(Guid runId) => _processRegistrationService.GetProcess(runId);

    public ObservedProject? GetProject(Guid runId, Guid buildId) => _processRegistrationService.GetProject(runId, buildId);

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            throw new InvalidOperationException("Server is already started.");
        }

        ValidateFlightRecorderOptions();

        _log.LogInformation("Starting WebSocket server on port {Port}...", _options.Port);
        var started = false;

        try
        {
            _observationTickPipeline.SetObservationTickCallback(_observationTickCallback);
            _observationTickPipeline.Start();
            _router.OnClientConnected += OnClientConnected;
            _router.OnClientDisconnected += OnClientDisconnected;
            _observationConfigurationService.BindingReported += OnObservationConfigurationBindingReported;
            _observationConfigurationService.ObservationConfigurationChanged += OnObservationConfigurationChanged;
            // The debugger itself realizes `Screenshot`. Changes to the intent are not sent to the debuggee, and reach the capture worker through this subscription
            // (connected before the persistence read-back, so that the intent restored at startup is not missed either).
            _observationConfigurationService.ObservationConfigurationChanged += _screenshotCaptureWorker.OnObservationConfigurationChanged;
            _screenshotCaptureWorker.CoverageChanged += OnScreenshotCoverageChanged;
            _screenshotCaptureWorker.AvailabilityChanged += OnScreenshotCaptureAvailabilityChanged;
            _recordingReadService.UsageChanged += OnOpenedRecordingUsageChanged;
            _observationConfigurationPersistence.StateChanged += OnObservationConfigurationPersistenceStateChanged;
            _noticeStore.Reported += OnNoticeReported;

            // Finish the persistence read-back before the server accepts connections, so that the registration of a debuggee
            // does not run before the read-back of the observation configuration from the files.
            await _observationConfigurationPersistence.StartAsync(cancellationToken).ConfigureAwait(false);

            // Initialize the session output before the server accepts connections too (so that the first registration or tick does not arrive before the initialization).
            // The manifest writer initializes the session directory, so start it before the other two writers.
            await _sessionRunManifestWriter.StartAsync(cancellationToken).ConfigureAwait(false);
            await _executionActivitySessionWriter.StartAsync(cancellationToken).ConfigureAwait(false);
            await _traceLogSessionWriter.StartAsync(cancellationToken).ConfigureAwait(false);

            // Start the capture worker before accepting connections (so that the window of the first run is not missed).
            // If the capture port is not registered or there is no `.rtd` root, this call does nothing (whether there is an intent is checked every cycle)
            _screenshotCaptureWorker.Start();
            await _server.StartAsync(this, cancellationToken).ConfigureAwait(false);

            started = true;
            _started = true;
            _log.LogInformation("Server started successfully on port {Port}", _options.Port);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to start server on port {Port}", _options.Port);
            throw;
        }
        finally
        {
            if (!started)
            {
                try
                {
                    await StopAsync().ConfigureAwait(false);
                }
#pragma warning disable RTD1801 // The catch above rethrows the startup failure. This is the cleanup after the failed startup
                catch (Exception ex)
#pragma warning restore RTD1801
                {
                    _log.LogWarning(ex, "Error occurred while cleaning up after start failure");
                }
            }
        }
    }

    /// <summary>Stops. ct is used only to abort the graceful waits (session drain, tick drain); the stop itself always runs to completion.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _router.OnClientConnected -= OnClientConnected;
        _router.OnClientDisconnected -= OnClientDisconnected;
        _observationConfigurationService.BindingReported -= OnObservationConfigurationBindingReported;
        _observationConfigurationService.ObservationConfigurationChanged -= OnObservationConfigurationChanged;
        _observationConfigurationService.ObservationConfigurationChanged -= _screenshotCaptureWorker.OnObservationConfigurationChanged;
        _screenshotCaptureWorker.CoverageChanged -= OnScreenshotCoverageChanged;
        _screenshotCaptureWorker.AvailabilityChanged -= OnScreenshotCaptureAvailabilityChanged;
        _recordingReadService.UsageChanged -= OnOpenedRecordingUsageChanged;
        _observationConfigurationPersistence.StateChanged -= OnObservationConfigurationPersistenceStateChanged;
        _noticeStore.Reported -= OnNoticeReported;
        _started = false;

        _log.LogInformation("Stopping server...");

        // Stop persistence first and flush the changes not yet written (the rest of the stop does not change the configuration).
        try
        {
            await _observationConfigurationPersistence.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while flushing configuration persistence during shutdown");
        }
        // Actively close the remaining sessions before stopping the server. Kestrel's graceful shutdown
        // waits for in-progress WebSocket requests to complete, so in any other order it would block
        // until ShutdownTimeout expires (forced abort) when sessions remain.
        try
        {
            await _router.DrainSessionsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while draining remaining sessions during shutdown");
        }

        try
        {
            await _server.DisposeAsync().ConfigureAwait(false);
            _log.LogInformation("Server stopped successfully");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while stopping WebSocket server during shutdown");
        }

        try
        {
            await _router.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while disposing message router during shutdown");
        }

        try
        {
            await _observationTickPipeline.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while stopping observation tick processing during shutdown");
        }

        // The subscription to disconnection events was removed at the beginning, so the cleanup at session end no longer fires.
        // After the received ticks have been processed (tick processing is stopped), drain the remaining processes directly here, and guarantee that the repository and pending Inspects
        // are empty once Stop completes (do not leave callers awaiting an Inspect waiting forever).
        // The per-project observation configuration registry does not belong to a process session, so it is not discarded.
        foreach (var process in _processRegistrationService.GetProcesses())
        {
            // Leave no file writes behind after the stop (wait for the rewrite of run-info for the run end). Do not let the failure of one run stop the cleanup of the remaining runs.
            try
            {
                if (HandleClientDisconnected(process.WebSocketClientId, rewriteRunInfoInBackground: false) is { } terminated)
                {
                    await _sessionRunManifestWriter.OnRunInfoChangedAsync(terminated, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to end a run during shutdown: RunId={RunId}", process.RunId);
            }
        }

        // Rewrites of the run ledger start as fire-and-forget at disconnections and marks. Stop them here and wait for them to end, so that no writes are left behind after the stop
        try
        {
            await _sessionRunManifestWriter.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while stopping the run ledger output during shutdown");
        }

        // Close after the tick pipeline has stopped (accept writes up to those from the last tick, then drain the pending writes / queue).
        try
        {
            // Wait until the worker thread finishes the stopped row and the compression (leave no half-written index)
            _screenshotCaptureWorker.Dispose();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while stopping screenshot capture during shutdown");
        }

        try
        {
            await _traceLogSessionWriter.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while stopping trace log session output during shutdown");
        }

        try
        {
            await _executionActivitySessionWriter.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed while stopping execution facts session output during shutdown");
        }
    }

    /// <summary>Does not accept a window size of 0 (does not make a record that keeps nothing; a Layer 2 memory limit of 0 remains as a setting that disables Layer 2).</summary>
    private void ValidateFlightRecorderOptions()
    {
        if (_options.FlightRecorderRingTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DebuggerHostOptions.FlightRecorderRingTicks),
                _options.FlightRecorderRingTicks,
                "Flight recorder ring size (ticks) must be positive.");
        }

        if (_options.FlightRecorderMemoryLimitBytesPerProject <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DebuggerHostOptions.FlightRecorderMemoryLimitBytesPerProject),
                _options.FlightRecorderMemoryLimitBytesPerProject,
                "Flight recorder memory limit per project must be positive.");
        }
    }

    private void OnClientConnected(Guid clientId)
    {
        _log.LogInformation("Client connected: {ClientId}", clientId);

        try
        {
            // The handler's ct has the broker's lifetime. Pass it all the way down so that, when the session stops, the receive loop does not stay blocked
            // waiting for the configuration gate or for the backpressure of the tick queue
            // (only the process registration has no wait; writing the run ledger is a short one-off IO, and does not use ct so as not to leave it half-written).
            _router.RegisterAsyncHandler<ProcessRegistrationMessage>(clientId, (msg, _) => HandleProcessRegistrationAsync(msg, clientId));
            _router.RegisterAsyncHandler<ProjectRegistrationMessage>(clientId, (msg, ct) => HandleProjectRegistrationAsync(msg, clientId, ct));
            _router.RegisterAsyncHandler<ObservationTickMessage>(clientId, (msg, ct) => HandleObservationTickAsync(msg, clientId, ct));
            _router.RegisterAsyncHandler<RunEndMessage>(clientId, (msg, ct) => _observationTickPipeline.EnqueueRunEndAsync(clientId, msg, ct).AsTask());
            _router.SetUnhandledMessageHandler(clientId, description => _unrecordedObservationReporter.ReportForConnection(
                clientId,
                new UnrecordedObservation(UnrecordedObservationReason.UnknownMessage, BuildId: null, ProjectName: null, FirstTickSeq: null),
                $"{description} was dropped."));
            _router.RegisterSyncHandler<InspectResponseMessage>(clientId, _inspectRequestService.HandleResponse);
            _router.RegisterSyncHandler<ObservationConfigurationAppliedMessage>(clientId, msg => HandleObservationConfigurationApplied(msg, clientId));
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to register message handlers for client {ClientId}", clientId);
            throw;
        }
    }

    /// <summary>Handles the disconnection after the ticks and the end signal received from that connection have been processed (otherwise the last tick would be discarded as from "a connection whose run is unknown", and how the run ended would be decided before the signal).</summary>
    private void OnClientDisconnected(Guid clientId)
    {
        _log.LogInformation("Client disconnected: {ClientId}", clientId);
        _observationTickPipeline.EnqueueDisconnected(clientId, () => HandleClientDisconnected(clientId));
    }

    // internal so that tests can call it directly (in the product it is called after a disconnection, in the order of the tick processing loop).
    /// <param name="rewriteRunInfoInBackground">Whether to start writing the run end to run-info without waiting for it (from the tick processing loop; on the stop path the caller waits).</param>
    /// <returns>The run that ended. null if this connection has no run.</returns>
    internal ObservedProcess? HandleClientDisconnected(Guid clientId, bool rewriteRunInfoInBackground = true)
    {
        // The actual unregistration (repository operations, the warning for an unregistered client) is on the service side. This has only the dispatch to each service
        var terminatedProcess = _processRegistrationService.UnregisterProcess(clientId);
        if (terminatedProcess == null)
        {
            return null;
        }

        // The observation configuration belongs to the per-project registry (the source of configuration) and is not discarded with a process session
        // (it is reapplied automatically from the registry when the project is registered again).

        // Call after UnregisterProcess. Calling it earlier would leave the entries of the disconnecting process as "references from a connected one".
        _observationConfigurationService.PruneDisconnected();

        // Pending Inspect requests belong to the transport/session lifecycle. Do not keep them waiting for a response; complete them with a `Disconnected` response.
        _inspectRequestService.AbandonPendingRequestsForRun(terminatedProcess.RunId);

        // run-info holds the end (whether it ended by disconnection).
        if (rewriteRunInfoInBackground)
        {
            _ = _sessionRunManifestWriter.OnRunInfoChangedAsync(terminatedProcess);
        }

        var args = ProcessEventArgsConverter.ConvertTerminated(terminatedProcess);
        SafeEventRaiser.Raise(
            _log,
            () => ProcessTerminated?.Invoke(args),
            "ProcessTerminated callback failed for RunId={RunId}, ClientId={ClientId}",
            terminatedProcess.RunId, clientId);

        return terminatedProcess;
    }

    private async Task HandleProcessRegistrationAsync(ProcessRegistrationMessage processRegistration, Guid webSocketClientId)
    {
        // The time at the entrance. The difference from the end time (Process registered) is the processing time, and from the connection to here is the time spent waiting for it to arrive
        _log.LogDebug("Received ProcessRegistrationMessage: ClientId={ClientId}, PID={ProcessId}, Name={ProcessName}",
            webSocketClientId, processRegistration.ProcessId, processRegistration.ProcessName);

        var observedProcess = _processRegistrationService.RegisterProcess(processRegistration, webSocketClientId, _router.PeerOf(webSocketClientId));

        // The run ledger (run-info / session-info index) is written upon registration = the run announcing itself (the run folder is placed before any tick).
        await _sessionRunManifestWriter.OnProcessRegisteredAsync(observedProcess).ConfigureAwait(false);

        var args = ProcessEventArgsConverter.ConvertConnected(observedProcess);
        SafeEventRaiser.Raise(
            _log,
            () => ProcessConnected?.Invoke(args),
            "ProcessConnected callback failed for RunId={RunId}, ClientId={ClientId}",
            observedProcess.RunId, webSocketClientId);
    }

    private async Task HandleProjectRegistrationAsync(ProjectRegistrationMessage projectRegistration, Guid clientId, CancellationToken cancellationToken)
    {
        _log.LogDebug(
            "Received ProjectRegistrationMessage: ClientId={ClientId}, ProjectName={ProjectName}, BuildId={BuildId}, MapBytes={MapBytes}, SourceSnapshotBytes={SourceSnapshotBytes}",
            clientId, projectRegistration.ProjectName, projectRegistration.BuildIdGuid,
            projectRegistration.InstrumentationMapBytes?.Length ?? 0, projectRegistration.SourceSnapshotBytes?.Length ?? 0);

        var observedProject = await _processRegistrationService.RegisterProjectAsync(projectRegistration, clientId).ConfigureAwait(false);
        if (observedProject == null)
        {
            return;
        }

        var process = _processRegistrationService.GetProcessByClientId(clientId);
        if (process == null)
        {
            return;
        }

        // Rewrite the project list of run-info (the index of the storage locations of the Execution Facts).
        await _sessionRunManifestWriter.OnRunInfoChangedAsync(process, cancellationToken).ConfigureAwait(false);

        await _observationConfigurationService.ApplyObservationConfigurationAsync(process.RunId, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleObservationTickAsync(ObservationTickMessage message, Guid clientId, CancellationToken cancellationToken)
    {
        await _observationTickPipeline.EnqueueAsync(clientId, message, cancellationToken).ConfigureAwait(false);
    }

    private void HandleObservationConfigurationApplied(ObservationConfigurationAppliedMessage message, Guid clientId)
    {
        // Resolving connection → run and BuildId → project, and judging what is unregistered, are on the service side. This has only raising the event of the resolved result
        var report = _observationConfigurationService.ResolveAppliedReport(message, clientId);
        if (report == null)
        {
            return;
        }

        SafeEventRaiser.Raise(
            _log,
            () => ObservationConfigurationAppliedReported?.Invoke(report),
            "ObservationConfigurationAppliedReported callback failed for RunId={RunId}, BuildId={BuildId}",
            report.RunId, report.BuildId);
    }

    private void OnObservationConfigurationBindingReported(Public.ObservationConfiguration.ObservationConfigurationBindingReport report)
    {
        SafeEventRaiser.Raise(
            _log,
            () => ObservationConfigurationBindingReported?.Invoke(report),
            "ObservationConfigurationBindingReported callback failed for Kind={ObservationConfigurationKind}, Project={ProjectStableKey}, BuildId={BuildId}",
            report.ObservationConfigurationKind, report.ProjectStableKey, report.BuildId);
    }

    private void OnObservationConfigurationChanged(ObservationConfigurationSnapshot snapshot)
    {
        SafeEventRaiser.Raise(
            _log,
            () => ObservationConfigurationChanged?.Invoke(snapshot),
            "ObservationConfigurationChanged callback failed for Revision={Revision}",
            snapshot.Revision);
    }

    private void OnObservationConfigurationPersistenceStateChanged(ObservationConfigurationPersistenceState state)
    {
        SafeEventRaiser.Raise(
            _log,
            () => ObservationConfigurationPersistenceStateChanged?.Invoke(state),
            "ObservationConfigurationPersistenceStateChanged callback failed for {DirectoryPath}",
            state.DirectoryPath);
    }

    private void OnRecordingsChanged()
        => SafeEventRaiser.Raise(_log, () => RecordingsChanged?.Invoke(), "RecordingsChanged callback failed");

    private void OnOpenedRecordingUsageChanged(OpenedRecordingUsage usage)
    {
        SafeEventRaiser.Raise(
            _log,
            () => OpenedRecordingUsageChanged?.Invoke(usage),
            "OpenedRecordingUsageChanged callback failed: Count={Count}, Limit={Limit}",
            usage.Count, usage.Limit);
    }

    private void OnScreenshotCaptureAvailabilityChanged()
        => SafeEventRaiser.Raise(_log, () => ScreenshotCaptureAvailabilityChanged?.Invoke(), "ScreenshotCaptureAvailabilityChanged callback failed");

    private void OnScreenshotCoverageChanged(ScreenshotCoverageChanged change)
    {
        SafeEventRaiser.Raise(
            _log,
            () => ScreenshotCoverageChanged?.Invoke(change),
            "ScreenshotCoverageChanged callback failed for RunId={RunId}, ProjectStableKey={ProjectStableKey}",
            change.Key.RunId, change.Key.ProjectStableKey);
    }

    private void OnNoticeReported(Notice notice)
    {
        SafeEventRaiser.Raise(
            _log,
            () => NoticeReported?.Invoke(notice),
            "NoticeReported callback failed for Sequence={Sequence}, Kind={Kind}",
            notice.Sequence, notice.Kind);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await StopAsync().ConfigureAwait(false);
    }

    /// <summary>Distributes the same tick to the screenshot capture worker, the two session writers of Execution Facts, and the external callback. A failure of any one does not stop delivery to the others.</summary>
    private sealed class CompositeObservationTickCallback(
        ILogger logger,
        ExecutionActivitySessionWriter executionActivityWriter,
        TraceLogSessionWriter traceLogWriter,
        ScreenshotCaptureWorker screenshotCaptureWorker) : IObservationTickCallback
    {
        public IObservationTickCallback? ExternalCallback { get; set; }

        public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
        {
            // The entry point of the capture worker only assigns run → latest tick (does neither capturing nor IO).
            // Designed so that the observation thread is not held up by the time capturing takes (observation-store.md「観測事実の保持と取り出し > 各モジュールが保持するデータと量」)
            SafeEventRaiser.Raise(logger, () => screenshotCaptureWorker.OnObservationTick(observationTickUpdate),
                "Screenshot capture tap failed: PID={ProcessId}, TickSeq={TickSeq}", observationTickUpdate.ProcessId, observationTickUpdate.TickSeq);
            SafeEventRaiser.Raise(logger, () => executionActivityWriter.OnObservationTick(observationTickUpdate),
                "Execution facts session tap failed: PID={ProcessId}, TickSeq={TickSeq}", observationTickUpdate.ProcessId, observationTickUpdate.TickSeq);
            SafeEventRaiser.Raise(logger, () => traceLogWriter.OnObservationTick(observationTickUpdate),
                "Trace log session tap failed: PID={ProcessId}, TickSeq={TickSeq}", observationTickUpdate.ProcessId, observationTickUpdate.TickSeq);
            SafeEventRaiser.Raise(logger, () => ExternalCallback?.OnObservationTick(observationTickUpdate),
                "ObservationTick callback failed: PID={ProcessId}, TickSeq={TickSeq}", observationTickUpdate.ProcessId, observationTickUpdate.TickSeq);
        }
    }
}
