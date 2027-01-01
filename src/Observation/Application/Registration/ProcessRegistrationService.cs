using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using System.Text.Json;

namespace RealtimeDebugger.Observation.Application.Registration;

/// <summary>Handles registration, unregistration, and lookup of process sessions. The only entry point, so that the orchestrator never touches the repository directly. Registration rejections are left in a Notice in addition to the log.</summary>
internal sealed class ProcessRegistrationService(
    ILogger<ProcessRegistrationService> logger,
    ProcessRepository processRepository,
    BuildSnapshotStore buildSnapshotStore,
    DebuggerHostOptions options,
    NoticeStore notices,
    UnrecordedObservationReporter unrecordedObservationReporter,
    TimeProvider timeProvider)
{
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly UnrecordedObservationReporter _unrecordedObservationReporter = unrecordedObservationReporter;
    private readonly ILogger<ProcessRegistrationService> _log = logger;
    private readonly ProcessRepository _processRepository = processRepository;
    private readonly BuildSnapshotStore _buildSnapshotStore = buildSnapshotStore;
    private readonly DebuggerHostOptions _options = options;
    private readonly NoticeStore _notices = notices;

    // Delegation targets of the public API queries (used by the expression-bodied relays in the orchestrator)
    public IEnumerable<ObservedProcess> GetProcesses() => _processRepository.GetAll();

    public ObservedProcess? GetProcess(Guid runId) => _processRepository.GetByRunId(runId);

    public ObservedProcess? GetProcessByClientId(Guid webSocketClientId) => _processRepository.GetByWebSocketClientId(webSocketClientId);

    public ObservedProject? GetProject(Guid runId, Guid buildId) => _processRepository.GetProject(runId, buildId);

    /// <param name="peer">The peer of the connection the registration arrived on. Decides whether the declared process id is confirmed (a reconnection decides again, because it is another connection).</param>
    public ObservedProcess RegisterProcess(ProcessRegistrationMessage processRegistration, Guid webSocketClientId, ConnectionPeer peer)
    {
        try
        {
            // The run id is the unit of recording for Execution Facts (required by the contract). A registration that does not claim one is not accepted (debuggee / debugger are switched together, so this does not happen normally)
            if (processRegistration.RunIdGuid == Guid.Empty)
            {
                throw new InvalidDataException("Process registration RunId must not be empty.");
            }

            // Never let a registration without a run start time claim the year 1970 (a broken or fake peer).
            if (processRegistration.RunStartedAt is null)
            {
                throw new InvalidDataException("Process registration must carry a valid run start time.");
            }

            ReleaseExpiredRetainedRuns();

            var confirmedProcessId = peer.Confirm(processRegistration.ProcessIdOrNull);

            // A reconnection of the same run keeps using its records as is (projects, the windows of both layers, the latest recorded values), and replaces only the connection.
            var existing = _processRepository.FindForReconnect(processRegistration.RunIdGuid);
            if (existing != null)
            {
                _processRepository.Rebind(existing, webSocketClientId, confirmedProcessId);
                _log.LogInformation("Run reconnected; keeping its records: PID={ProcessId}, Name={ProcessName}, RunId={RunId}",
                    existing.ProcessId, existing.ProcessName, existing.RunId);
                return existing;
            }

            var observedProcess = ObservedProcessConverter.Convert(processRegistration, webSocketClientId, confirmedProcessId);

            _processRepository.Register(observedProcess, webSocketClientId);

            _log.LogInformation("Process registered: PID={ProcessId}, Name={ProcessName}, Machine={MachineName}, RunId={RunId}",
                processRegistration.ProcessId, processRegistration.ProcessName, processRegistration.MachineName, processRegistration.RunIdGuid);

            return observedProcess;
        }
        catch (Exception ex)
        {
            // Leave the rejection in a Notice regardless of the reason (observations on this connection have no run and are not recorded anywhere from here on). There is no run, so it has no destination (addressed to the debugger).
            _notices.Report(
                NoticeKind.RegistrationRejected,
                detail: $"{ex.Message} PID={processRegistration.ProcessId}, Name={processRegistration.ProcessName}");
            _log.LogError(ex, "Failed to process ProcessRegistrationMessage: PID={ProcessId}, Name={ProcessName}",
                processRegistration.ProcessId, processRegistration.ProcessName);
            throw;
        }
    }

    /// <summary>Unregisters the process session of a disconnected client, and sets how it ended (the counterpart of <see cref="RegisterProcess"/>). null if this connection has no current run.</summary>
    /// <remarks>
    /// A run disconnected without an end signal is kept for a certain time in case it reconnects (<see cref="DebuggerHostOptions.DisconnectedRunRetention"/>).
    /// Failures are thrown (how the run ended is not set, so the caller that handles the disconnection makes a mark addressed to the run).
    /// </remarks>
    public ObservedProcess? UnregisterProcess(Guid webSocketClientId)
    {
        ReleaseExpiredRetainedRuns();

        var terminatedProcess = _processRepository.Unregister(webSocketClientId);
        if (terminatedProcess == null)
        {
            _log.LogInformation("Client {ClientId} disconnected without a current run (not registered, or the run already reconnected)", webSocketClientId);
            return null;
        }

        var end = terminatedProcess.MarkEnded();
        if (end.Kind == RunEndKind.Disconnected)
        {
            _processRepository.Retain(terminatedProcess, _timeProvider.GetUtcNow());
        }

        _log.LogInformation("Process terminated: PID={ProcessId}, Name={ProcessName}, End={EndKind}, LastTickSeq={LastTickSeq}",
            terminatedProcess.ProcessId, terminatedProcess.ProcessName, end.Kind, end.LastReceivedTickSeq);

        return terminatedProcess;
    }

    private void ReleaseExpiredRetainedRuns()
        => _processRepository.ReleaseRetainedBefore(_timeProvider.GetUtcNow() - _options.DisconnectedRunRetention);

    /// <summary>Registers a project. The process it belongs to is looked up from the connection (client id) (the registration message has no process id).</summary>
    /// <remarks>Uses only the Map and source that arrived in the registration message, and never reads paths of the debuggee's PC.</remarks>
    public async Task<ObservedProject?> RegisterProjectAsync(ProjectRegistrationMessage projectRegistration, Guid webSocketClientId)
    {
        ProjectInstrumentationMap? instrumentationMap = null;
        try
        {
            instrumentationMap = InstrumentationMapValidation.ReadRegistered(projectRegistration.InstrumentationMapBytes);

            var observedProcess = _processRepository.GetByWebSocketClientId(webSocketClientId);
            if (observedProcess == null)
            {
                _log.LogWarning("ObservedProcess not found for ClientId={ClientId} when registering project {ProjectName}",
                    webSocketClientId, projectRegistration.ProjectName);
                ReportProjectRejected(projectRegistration, webSocketClientId, instrumentationMap, $"Process is not registered for the connection: {projectRegistration.ProjectName}");
                return null;
            }

            ValidateBuildIdentity(projectRegistration, instrumentationMap);

            // When it registers again on a reconnection, keep using the project of the same build (the windows of both layers, the latest recorded values) without replacing it.
            var existingProject = observedProcess.GetProject(projectRegistration.BuildIdGuid);
            if (existingProject != null)
            {
                _log.LogInformation("Project re-registered; keeping its records: BuildId={BuildId}, ProjectName={ProjectName}, RunId={RunId}",
                    projectRegistration.BuildIdGuid, projectRegistration.ProjectName, observedProcess.RunId);
                return existingProject;
            }

            var readableProjectRoot = InstrumentationMapValidation.ReadableProjectRoot(instrumentationMap);
            var observedProject = ObservedProjectConverter.Convert(
                projectRegistration,
                instrumentationMap,
                readableProjectRoot,
                new FlightRecorderRetention(
                    _options.FlightRecorderRingTicks,
                    _options.FlightRecorderMemoryLimitBytesPerProject,
                    _options.FlightRecorderTraceMemoryLimitBytesPerProject,
                    _options.FlightRecorderCheckpointIntervalTicks));

            // Take in the Build Snapshot (one copy per BuildId; a failure is also held as a state), and detect drift from the current disk (only up to securing the facts).
            var deliveredSource = DeliveredSourceSnapshot.From(projectRegistration);
            observedProject.BuildSnapshot = await _buildSnapshotStore.ImportAsync(instrumentationMap, deliveredSource).ConfigureAwait(false);
            observedProject.StatementAnchors = StatementAnchorTableReader.Read(instrumentationMap, deliveredSource.Archive);
            var sourceDrift = _buildSnapshotStore.DetectDrift(instrumentationMap, readableProjectRoot);
            observedProject.SourceDrift = sourceDrift;
            var drifted = sourceDrift.Drifts.Where(drift => drift.Kind != SourceDriftKind.Unverifiable).ToList();
            if (drifted.Count > 0)
            {
                _log.LogWarning(
                    "Source drift detected against build-time hashes: BuildId={BuildId}, DriftedFiles={DriftedFileCount} (first: {FirstDriftedFile})",
                    instrumentationMap.BuildId, drifted.Count, drifted[0].FileRelativePath);
            }

            observedProcess.AddProject(observedProject);

            _log.LogInformation("Project registered: BuildId={BuildId}, ProjectName={ProjectName}, RunId={RunId}",
                projectRegistration.BuildIdGuid, projectRegistration.ProjectName, observedProcess.RunId);

            return observedProject;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // Failures in decompressing the Map, validating its content, and matching the BuildId.
            ReportProjectRejected(projectRegistration, webSocketClientId, instrumentationMap, ex.Message);
            _log.LogWarning(
                ex,
                "Project registration is invalid: RegistrationBuildId={RegistrationBuildId}, ProjectName={ProjectName}. Skipping project registration.",
                projectRegistration.BuildIdGuid,
                projectRegistration.ProjectName);
        }
        catch (Exception ex)
        {
            ReportProjectRejected(projectRegistration, webSocketClientId, instrumentationMap, ex.Message);
            _log.LogError(ex, "Failed to process ProjectRegistrationMessage for project {ProjectName}", projectRegistration.ProjectName);
        }

        return null;
    }

    /// <summary>A registration rejection of a project is addressed to the run. BuildId comes from the registration message; ProjectStableKey is included only when the Map could be read.</summary>
    /// <remarks>The rejection is an event in which the debugger refused (a Notice). Its result, "this run does not record the project", is a fact that does not go away, so if the run is known it is also left as a mark on the run.</remarks>
    [Governance.LeavesMark]
    private void ReportProjectRejected(
        ProjectRegistrationMessage projectRegistration,
        Guid webSocketClientId,
        ProjectInstrumentationMap? instrumentationMap,
        string detail)
    {
        var projectStableKey = instrumentationMap?.ProjectStableKey;
        var process = _processRepository.GetByWebSocketClientId(webSocketClientId);
        Guid? buildId = projectRegistration.HasValidBuildId && projectRegistration.BuildIdGuid != Guid.Empty ? projectRegistration.BuildIdGuid : null;
        _notices.Report(
            NoticeKind.RegistrationRejected,
            runId: process?.RunId,
            buildId: buildId,
            projectStableKey: string.IsNullOrEmpty(projectStableKey) ? null : projectStableKey,
            detail: detail);

        if (process != null)
        {
            _unrecordedObservationReporter.Report(
                process,
                new UnrecordedObservation(
                    UnrecordedObservationReason.ProjectRejected,
                    buildId,
                    string.IsNullOrEmpty(projectRegistration.ProjectName) ? null : projectRegistration.ProjectName,
                    FirstTickSeq: null),
                detail);
        }
    }

    private static void ValidateBuildIdentity(
        ProjectRegistrationMessage message,
        ProjectInstrumentationMap instrumentationMap)
    {
        if (message.BuildIdGuid == Guid.Empty)
        {
            throw new InvalidDataException("Project registration BuildId must not be empty.");
        }

        if (instrumentationMap.BuildId == Guid.Empty)
        {
            throw new InvalidDataException("ProjectInstrumentationMap BuildId must not be empty.");
        }

        if (message.BuildIdGuid != instrumentationMap.BuildId)
        {
            throw new InvalidDataException(
                $"Project registration BuildId does not match ProjectInstrumentationMap. RegistrationBuildId={message.BuildIdGuid}, MapBuildId={instrumentationMap.BuildId}.");
        }
    }
}
