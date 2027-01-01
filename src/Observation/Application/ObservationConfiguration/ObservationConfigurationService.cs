using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using System.Collections.Concurrent;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>The only entry point for configuration (intent). Serializes whole replacement of Observation Sets, switching the current set, and operations per row and per `Screenshot` with one gate; replaces the registry, distributes to all connected processes, and assembles the Acceptance Result.</summary>
/// <remarks>
/// Row operations do read-modify-write inside the gate, and add an anchor from the connected builds to rows without one (rejected if it cannot be added).
/// The Acceptance Result (validation, binding of all connected builds, Revision) is returned synchronously; the Applied Report (the version the debuggee finished applying, and the Watch Expression compile results)
/// arrives as an asynchronous notification after a round trip to the debuggee, is held as state, and is exposed on the read port. A rejection is put in the Acceptance Result and also left in a Notice (it does not change the registry, so anyone but the requester can learn of it only there).
/// </remarks>
internal sealed class ObservationConfigurationService(
    ILogger<ObservationConfigurationService> logger,
    ProcessRepository processRepository,
    IObservationConfigurationMessageSender messageSender,
    ObservationConfigurationRegistry acceptedObservationConfigurations,
    NoticeStore notices)
{
    private readonly ILogger<ObservationConfigurationService> _log = logger;
    private readonly ProcessRepository _processRepository = processRepository;
    private readonly IObservationConfigurationMessageSender _messageSender = messageSender;
    private readonly ObservationConfigurationRegistry _acceptedObservationConfigurations = acceptedObservationConfigurations;
    private readonly NoticeStore _notices = notices;

    // Protects: serialization of registry replacement and its distribution (guarantees sending in revision order), and the read-modify-write of entry operations.
    // Does not protect: raising binding report / ObservationConfigurationChanged (done outside the gate).
    private readonly SemaphoreSlim _observationConfigurationGate = new(1, 1);

    // Judged (project, build, kind) → latest Binding Report. A memo to avoid reporting a re-judgment of the same revision, and also the "latest binding" of the read port.
    // A ConcurrentDictionary because there are two writers: ReportBinding inside the gate, and PruneDisconnected on the disconnection thread.
    private readonly ConcurrentDictionary<(string ProjectStableKey, Guid BuildId, ObservationConfigurationKind Kind), ObservationConfigurationBindingReport> _latestBindings = new();

    // Latest Applied Report per run × build (state for exposing the asynchronous notification from the debuggee round trip on the read port).
    private readonly ConcurrentDictionary<(Guid RunId, Guid BuildId), ObservationConfigurationAppliedReport> _latestAppliedReports = new();

    public event Action<ObservationConfigurationBindingReport>? BindingReported;

    public event Action<ObservationConfigurationSnapshot>? ObservationConfigurationChanged;

    /// <summary>The current intent, and the latest binding / Applied Reports for the connected builds. The state can be restored from the read port alone. The persistence state is received from its owner (<see cref="ObservationConfigurationPersistence"/>) and included.</summary>
    public ObservationConfigurationView GetView(ObservationConfigurationPersistenceState persistence)
        => new(
            _acceptedObservationConfigurations.Current,
            [.. _latestBindings.Values.OrderBy(report => report.ProjectStableKey, StringComparer.Ordinal).ThenBy(report => report.BuildId).ThenBy(report => report.ObservationConfigurationKind)],
            [.. _latestAppliedReports.Values.OrderBy(report => report.ProjectStableKey, StringComparer.Ordinal).ThenBy(report => report.RunId).ThenBy(report => report.BuildId)],
            persistence);

    public Task<ObservationConfigurationAcceptance> PutSetAsync(ObservationSet set, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(set);
        return MutateSetAsync(set.Id, _ => (set, null), projectStableKey: null, statementId: null, cancellationToken);
    }

    public Task<ObservationConfigurationAcceptance> RemoveSetAsync(string setId, CancellationToken cancellationToken = default)
        => MutateAsync(
            setId,
            configuration => configuration.TryGetSet(setId) == null
                ? (null, null, EntryNotFound(ObservationConfigurationValidator.SetLocation(setId)))
                : (configuration.WithoutSet(setId), null, null),
            projectStableKey: null,
            statementId: null,
            cancellationToken);

    /// <summary>Switches the current set. Places the rows of the new set anew on all connected processes (waits that were only in the previous set are released).</summary>
    public Task<ObservationConfigurationAcceptance> SetCurrentSetAsync(string setId, CancellationToken cancellationToken = default)
        => MutateAsync(
            setId,
            configuration => configuration.TryGetSet(setId) == null
                ? (null, null, EntryNotFound(ObservationConfigurationValidator.SetLocation(setId)))
                : (configuration.WithCurrentSet(setId), null, null),
            projectStableKey: null,
            statementId: null,
            cancellationToken);

    /// <summary>Creates an empty set. The id is decided from the name inside the gate (<see cref="ObservationSet.IdFromName"/>).</summary>
    public Task<ObservationConfigurationAcceptance> CreateSetAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        return MutateAsync(
            setId: string.Empty,
            configuration =>
            {
                var id = ObservationSet.IdFromName(name, configuration.Sets.ContainsKey);
                var trimmed = name.Trim();
                return (null, ObservationSet.Empty(id) with { Name = trimmed.Length == 0 ? id : trimmed }, null);
            },
            projectStableKey: null,
            statementId: null,
            cancellationToken);
    }

    public Task<ObservationConfigurationAcceptance> RenameSetAsync(string setId, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        return MutateSetAsync(
            setId,
            set => set == null
                ? (null, EntryNotFound(ObservationConfigurationValidator.SetLocation(setId)))
                : (set with { Name = name.Trim() }, null),
            projectStableKey: null,
            statementId: null,
            cancellationToken);
    }

    /// <summary>Changes only the note of the set. Trims leading and trailing whitespace, and removes the note if it is empty.</summary>
    public Task<ObservationConfigurationAcceptance> SetSetNoteAsync(string setId, string? note, CancellationToken cancellationToken = default)
    {
        var trimmed = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        return MutateSetAsync(
            setId,
            set => set == null
                ? (null, EntryNotFound(ObservationConfigurationValidator.SetLocation(setId)))
                : (set with { Note = trimmed }, null),
            projectStableKey: null,
            statementId: null,
            cancellationToken);
    }

    /// <summary>If there is a row for the same project and statement, replaces it in place; otherwise appends to the end.</summary>
    public Task<ObservationConfigurationAcceptance> PutRowAsync(string setId, ObservationSetRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        return UpdateRowAsync(setId, row.ProjectStableKey, row.StatementId, _ => row, cancellationToken);
    }

    public Task<ObservationConfigurationAcceptance> RemoveRowAsync(string setId, string projectStableKey, int statementId, CancellationToken cancellationToken = default)
        => MutateSetAsync(
            setId,
            set =>
            {
                var index = set == null ? -1 : IndexOf(set.Rows, row => IsRow(row, projectStableKey, statementId));
                return index < 0
                    ? (null, EntryNotFound(ObservationConfigurationValidator.RowLocation(setId, projectStableKey, statementId)))
                    : (set! with { Rows = RemoveAt(set.Rows, index) }, null);
            },
            projectStableKey,
            statementId,
            cancellationToken);

    /// <param name="update">From the current row (null if there is none) to the next row. null removes the row. The returned row must point to the same project and statement.</param>
    public Task<ObservationConfigurationAcceptance> UpdateRowAsync(
        string setId,
        string projectStableKey,
        int statementId,
        Func<ObservationSetRow?, ObservationSetRow?> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        return MutateSetAsync(
            setId,
            set =>
            {
                if (set == null)
                {
                    return (null, EntryNotFound(ObservationConfigurationValidator.SetLocation(setId)));
                }

                var index = IndexOf(set.Rows, row => IsRow(row, projectStableKey, statementId));
                var next = update(index < 0 ? null : set.Rows[index]);
                if (next == null)
                {
                    return (index < 0 ? set : set with { Rows = RemoveAt(set.Rows, index) }, null);
                }

                if (!IsRow(next, projectStableKey, statementId))
                {
                    throw new InvalidOperationException("The updated row must keep its project and statement.");
                }

                return (set with { Rows = index < 0 ? [.. set.Rows, next] : ReplaceAt(set.Rows, index, next) }, null);
            },
            projectStableKey,
            statementId,
            cancellationToken);
    }

    /// <summary>Places a `Screenshot` (replaces it if the project already has one).</summary>
    /// <remarks>Not sent to the debuggee (the debugger itself realizes it). The capture worker receives it through <see cref="ObservationConfigurationChanged"/> and starts / stops per run.</remarks>
    public Task<ObservationConfigurationAcceptance> PutScreenshotAsync(ScreenshotEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var errors = ObservationConfigurationValidator.Validate(entry);
        return errors.Count > 0
            ? Task.FromResult(Reject(setId: string.Empty, entry.ProjectStableKey, statementId: null, errors, _acceptedObservationConfigurations.Current.Revision))
            : MutateAsync(
                setId: string.Empty,
                configuration => (configuration.WithScreenshot(entry), null, null),
                entry.ProjectStableKey,
                statementId: null,
                cancellationToken);
    }

    /// <summary>Removes a `Screenshot` (stops capturing).</summary>
    public Task<ObservationConfigurationAcceptance> RemoveScreenshotAsync(string projectStableKey, CancellationToken cancellationToken = default)
        => MutateAsync(
            setId: string.Empty,
            configuration => configuration.Screenshots.ContainsKey(projectStableKey)
                ? (configuration.WithoutScreenshot(projectStableKey), null, null)
                : (null, null, EntryNotFound(ObservationConfigurationValidator.ScreenshotLocation(projectStableKey))),
            projectStableKey,
            statementId: null,
            cancellationToken);

    /// <summary>For the load at startup. If even one is invalid, changes nothing. Does not add anchors.</summary>
    public async Task<ObservationConfigurationAcceptance> ReplaceAllAsync(Func<AcceptedObservationConfiguration, AcceptedObservationConfiguration> mutate, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        ObservationConfigurationSnapshot snapshot;
        var bindingReports = new List<ObservationConfigurationBindingReport>();
        await _observationConfigurationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _acceptedObservationConfigurations.Current;
            var next = mutate(current.Accepted);
            var errors = ObservationConfigurationValidator.Validate(next);
            if (errors.Count > 0)
            {
                return ObservationConfigurationAcceptance.Rejected(errors, current.Revision);
            }

            snapshot = await ReplaceAndApplyAsync(next, bindingReports, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _observationConfigurationGate.Release();
        }

        PublishChange(snapshot, bindingReports);
        return ObservationConfigurationAcceptance.Accepted(snapshot.Revision, bindingReports);
    }

    /// <summary>Applies automatically from the registry when a project is registered. Sends nothing if configuration has never been set.</summary>
    public async Task ApplyObservationConfigurationAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        var bindingReports = new List<ObservationConfigurationBindingReport>();
        await _observationConfigurationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = _acceptedObservationConfigurations.Current;
            if (snapshot.Revision == 0)
            {
                return;
            }

            var process = _processRepository.GetByRunId(runId);
            if (process == null)
            {
                return;
            }

            await ApplyToProcessAsync(process, snapshot, bindingReports, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _observationConfigurationGate.Release();
        }

        PublishBindingReports(bindingReports);
    }

    /// <summary>Resolves what the Applied Report belongs to (connection → run, BuildId → project), and holds it as the latest for run × build. null if not registered.</summary>
    public ObservationConfigurationAppliedReport? ResolveAppliedReport(ObservationConfigurationAppliedMessage message, Guid clientId)
    {
        var process = _processRepository.GetByWebSocketClientId(clientId);
        if (process == null)
        {
            _log.LogWarning(
                "Configuration applied report received from unknown client {ClientId} (BuildId={BuildId})",
                clientId,
                message.BuildIdGuid);
            return null;
        }

        var project = process.GetProject(message.BuildIdGuid);
        if (project == null)
        {
            // Configuration is sent only to registered projects, so a report for an unknown build is an inconsistency (a bug). Do not leave the Watch Expression verdict at "waiting for the result".
            // An unknown connection (above) is a race with disconnection; the run is already gone, so there is nowhere to report it.
            _log.LogWarning(
                "Configuration applied report received for unknown project: RunId={RunId}, BuildId={BuildId}",
                process.RunId,
                message.BuildIdGuid);
            _notices.ReportInternalInconsistency(
                "configuration applied report",
                $"the applied report for build {message.BuildIdGuid} was dropped because the build is not registered in the run",
                runId: process.RunId,
                buildId: message.BuildIdGuid);
            return null;
        }

        var report = ObservationConfigurationAppliedReportConverter.Convert(process, project, message);
        _latestAppliedReports[(report.RunId, report.BuildId)] = report;
        return report;
    }

    /// <summary>Removes the binding memo of (project, build) pairs that no connected process refers to, and the Applied Reports of ended runs. Called when a process disconnects.</summary>
    /// <remarks>
    /// Cleanup so that the memo does not grow without bound in a long session with repeated rebuilds. There is a short race window in which an apply concurrent with a disconnection
    /// writes back the entry of a build that is gone, but it is accepted because the cleanup at the next disconnection collects it.
    /// </remarks>
    public void PruneDisconnected()
    {
        var liveBuilds = new HashSet<(string ProjectStableKey, Guid BuildId)>();
        var liveRuns = new HashSet<Guid>();
        foreach (var process in _processRepository.GetAll())
        {
            liveRuns.Add(process.RunId);
            foreach (var project in process.Projects.Values)
            {
                liveBuilds.Add((project.ProjectStableKey, project.BuildId));
            }
        }

        foreach (var key in _latestBindings.Keys)
        {
            if (!liveBuilds.Contains((key.ProjectStableKey, key.BuildId)))
            {
                _latestBindings.TryRemove(key, out _);
            }
        }

        foreach (var key in _latestAppliedReports.Keys)
        {
            if (!liveRuns.Contains(key.RunId))
            {
                _latestAppliedReports.TryRemove(key, out _);
            }
        }
    }

    private Task<ObservationConfigurationAcceptance> MutateSetAsync(
        string setId,
        Func<ObservationSet?, (ObservationSet? Set, ObservationConfigurationValidationError? Error)> mutate,
        string? projectStableKey,
        int? statementId,
        CancellationToken cancellationToken)
        => MutateAsync(
            setId,
            configuration =>
            {
                var (next, error) = mutate(configuration.TryGetSet(setId));
                return error != null ? (null, null, error) : (null, next, null);
            },
            projectStableKey,
            statementId,
            cancellationToken);

    /// <param name="mutate">Returns the next whole, or the set to replace (anchors are added and it is validated), or the reason for rejection.</param>
    /// <param name="projectStableKey">Destination of the Notice. null for set operations.</param>
    private async Task<ObservationConfigurationAcceptance> MutateAsync(
        string setId,
        Func<AcceptedObservationConfiguration, (AcceptedObservationConfiguration? Next, ObservationSet? Set, ObservationConfigurationValidationError? Error)> mutate,
        string? projectStableKey,
        int? statementId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setId);

        ObservationConfigurationSnapshot? snapshot = null;
        IReadOnlyList<ObservationConfigurationValidationError>? rejection = null;
        long currentRevision;
        var bindingReports = new List<ObservationConfigurationBindingReport>();
        await _observationConfigurationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _acceptedObservationConfigurations.Current;
            currentRevision = current.Revision;
            var (nextObservationConfiguration, nextSet, error) = mutate(current.Accepted);
            if (error != null)
            {
                rejection = [error];
            }
            else if (nextSet != null)
            {
                var (anchored, errors) = AnchorAndValidate(nextSet);
                if (errors.Count > 0)
                {
                    rejection = errors;
                }
                else
                {
                    nextObservationConfiguration = current.Accepted.WithSet(anchored);
                }
            }

            if (rejection == null)
            {
                snapshot = await ReplaceAndApplyAsync(nextObservationConfiguration!, bindingReports, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _observationConfigurationGate.Release();
        }

        // Raise the Notice of a rejection outside the gate too, like the event of an acceptance.
        if (rejection != null)
        {
            return Reject(setId, projectStableKey, statementId, rejection, currentRevision);
        }

        PublishChange(snapshot!, bindingReports);
        return ObservationConfigurationAcceptance.Accepted(snapshot!.Revision, bindingReports);
    }

    /// <summary>Call inside the gate. A row to which an anchor could not be added becomes a rejection with a reason.</summary>
    private (ObservationSet Set, IReadOnlyList<ObservationConfigurationValidationError> Errors) AnchorAndValidate(ObservationSet set)
    {
        var unavailable = new Dictionary<string, string>(StringComparer.Ordinal);
        var rows = new ObservationSetRow[set.Rows.Count];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = set.Rows[i];
            if (row.Anchor == null)
            {
                var (anchor, reason) = ResolveAnchor(row.ProjectStableKey, row.StatementId);
                row = row with { Anchor = anchor };
                if (reason != null)
                {
                    unavailable[$"{ObservationConfigurationValidator.SetLocation(set.Id)}.rows[{i}]"] = reason;
                }
            }

            rows[i] = row;
        }

        var anchored = set with { Rows = rows };
        var errors = ObservationConfigurationValidator.Validate(anchored)
            .Select(error => error.Kind == ObservationConfigurationValidationErrorKind.AnchorUnavailable && unavailable.TryGetValue(error.Location, out var reason)
                ? error with { Detail = reason }
                : error)
            .ToList();
        return (anchored, errors);
    }

    /// <summary>Gets it from the connected builds with that Key. Returns the reason if it cannot be obtained.</summary>
    private (StatementAnchor? Anchor, string? Reason) ResolveAnchor(string projectStableKey, int statementId)
    {
        var projects = _processRepository.GetAll()
            .SelectMany(process => process.Projects.Values)
            .Where(project => project.ProjectStableKey == projectStableKey)
            .ToList();
        if (projects.Count == 0)
        {
            return (null, $"no build of project '{projectStableKey}' is connected");
        }

        var anchors = projects.Select(project => project.StatementAnchors.AnchorOf(statementId)).Distinct().ToList();
        if (anchors.Contains(null))
        {
            return (null, $"StatementId {statementId} is not in a connected build of project '{projectStableKey}', or the source of the build was not delivered");
        }

        return anchors.Count == 1
            ? (anchors[0], null)
            : (null, $"the connected builds of project '{projectStableKey}' disagree on StatementId {statementId}");
    }

    /// <summary>Returns the rejection as an Acceptance Result, and leaves the same content in a Notice. Revision is the current value at the time of rejection (the registry does not change).</summary>
    private ObservationConfigurationAcceptance Reject(
        string setId,
        string? projectStableKey,
        int? statementId,
        IReadOnlyList<ObservationConfigurationValidationError> errors,
        long currentRevision)
    {
        _notices.Report(
            NoticeKind.ObservationConfigurationRejected,
            projectStableKey: projectStableKey,
            statementId: statementId,
            entryId: setId,
            revision: currentRevision,
            detail: string.Join("; ", errors.Select(error =>
                error.Detail == null ? $"{error.Kind} at {error.Location}" : $"{error.Kind} at {error.Location}: {error.Detail}")));
        return ObservationConfigurationAcceptance.Rejected(errors, currentRevision);
    }

    /// <summary>Call inside the gate. Replaces the registry and distributes to all connected processes.</summary>
    private async Task<ObservationConfigurationSnapshot> ReplaceAndApplyAsync(
        AcceptedObservationConfiguration configuration,
        List<ObservationConfigurationBindingReport> bindingReports,
        CancellationToken cancellationToken)
    {
        var snapshot = _acceptedObservationConfigurations.Replace(configuration);
        foreach (var process in _processRepository.GetAll())
        {
            await ApplyToProcessAsync(process, snapshot, bindingReports, cancellationToken).ConfigureAwait(false);
        }

        _log.LogInformation(
            "Configuration replaced: Revision={Revision}, SetCount={SetCount}",
            snapshot.Revision,
            configuration.Sets.Count);
        return snapshot;
    }

    private async Task ApplyToProcessAsync(
        ObservedProcess process,
        ObservationConfigurationSnapshot snapshot,
        List<ObservationConfigurationBindingReport> bindingReports,
        CancellationToken cancellationToken)
    {
        try
        {
            if (BuildMessage(process, snapshot, bindingReports) is not { } message)
            {
                return;
            }

            var accepted = await _messageSender.SendAsync(process.WebSocketClientId, message, cancellationToken).ConfigureAwait(false);
            if (!accepted)
            {
                // An absent peer is a normal case right after a disconnection. The observation configuration registry remains, so it is reapplied automatically at project registration after reconnection.
                _log.LogDebug(
                    "Configuration snapshot skipped (client disconnected): Revision={Revision}, RunId={RunId}",
                    snapshot.Revision,
                    process.RunId);
                return;
            }

            _log.LogDebug(
                "Configuration snapshot enqueued: Revision={Revision}, RunId={RunId}",
                snapshot.Revision,
                process.RunId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancellation (caused by the caller or by stopping) is not an apply failure, so propagate it without converting it to a warning.
            throw;
        }
        catch (Exception ex)
        {
            // An absent peer returns through "not accepted" above, so only an inconsistency in judgment or conversion (a bug) reaches here. The binding judgment assumes delivery,
            // so report it as an internal inconsistency to keep it from being read as "in effect".
            _notices.ReportInternalInconsistency(
                "configuration delivery",
                $"the configuration (revision {snapshot.Revision}) was not delivered to the debuggee; bindings may not be in effect. {ex.GetType().Name}: {ex.Message}",
                runId: process.RunId);
            _log.LogWarning(ex, "Failed to apply configuration to process. RunId={RunId}", process.RunId);
        }
    }

    /// <summary>Materializes the rows of the current set into one wire message. It is a whole replacement, so connected projects that do not appear in accepted are also included as empty snapshots to clear past configuration. null if there are no projects.</summary>
    /// <remarks>`Screenshot` does not appear here, because the debugger itself realizes it and there is nothing to send to the debuggee, and its judgment is also in the per-run `Screenshot Coverage` (configuration-persistence.md「観測設定の適用モデル」).</remarks>
    private ObservationConfigurationMessage? BuildMessage(
        ObservedProcess process,
        ObservationConfigurationSnapshot snapshot,
        List<ObservationConfigurationBindingReport> bindingReports)
    {
        if (process.Projects.Count == 0)
        {
            return null;
        }

        var payloads = new List<ProjectObservationConfigurationPayload>(process.Projects.Count);
        foreach (var project in process.Projects.Values)
        {
            var binding = ObservationConfigurationBindingJudge.Judge(project, snapshot.Accepted);

            ReportBinding(ObservationConfigurationKind.Tracepoint, project, snapshot.Revision, binding.TracepointResults, bindingReports);
            ReportBinding(ObservationConfigurationKind.WatchExpression, project, snapshot.Revision, binding.WatchExpressionResults, bindingReports);
            ReportBinding(ObservationConfigurationKind.WaitPoint, project, snapshot.Revision, binding.WaitPointResults, bindingReports);
            payloads.Add(new(project.BuildId, binding.TracepointBits, binding.LocalsNotRecordedBits, binding.WatchExpressions, binding.WaitPoints));
        }

        return ObservationConfigurationMessageConverter.Convert(snapshot.Revision, payloads);
    }

    private void ReportBinding(
        ObservationConfigurationKind kind,
        ObservedProject project,
        long revision,
        IReadOnlyList<ObservationConfigurationEntryBindingResult> entryResults,
        List<ObservationConfigurationBindingReport> bindingReports)
    {
        var key = (project.ProjectStableKey, project.BuildId, kind);
        if (entryResults.Count == 0)
        {
            // Remove a kind that no longer has results from the read port (memo) (keeps the "latest binding"). If there were entries until just before,
            // issue an empty report exactly once so that subscribers can clear the judgment of the previous version (it is in both the Acceptance Result and the event).
            if (_latestBindings.TryRemove(key, out _))
            {
                bindingReports.Add(new ObservationConfigurationBindingReport(kind, revision, project.ProjectStableKey, project.BuildId, []));
            }

            return;
        }

        if (_latestBindings.TryGetValue(key, out var judged) && judged.Revision == revision)
        {
            return;
        }

        var report = new ObservationConfigurationBindingReport(kind, revision, project.ProjectStableKey, project.BuildId, entryResults);
        _latestBindings[key] = report;

        var notBoundCount = entryResults.Count(result => result.Status != ObservationConfigurationEntryBindingStatus.Bound);
        if (notBoundCount > 0)
        {
            _log.LogWarning(
                "{ObservationConfigurationKind} configuration has entries that were not bound: ProjectStableKey={ProjectStableKey}, BuildId={BuildId}, Bound={BoundCount}, NotBound={NotBoundCount}",
                kind,
                project.ProjectStableKey,
                project.BuildId,
                entryResults.Count - notBoundCount,
                notBoundCount);
        }

        bindingReports.Add(report);
    }

    private void PublishChange(ObservationConfigurationSnapshot snapshot, IEnumerable<ObservationConfigurationBindingReport> bindingReports)
    {
        SafeEventRaiser.Raise(
            _log,
            () => ObservationConfigurationChanged?.Invoke(snapshot),
            "ObservationConfigurationChanged callback failed. Revision={Revision}",
            snapshot.Revision);
        PublishBindingReports(bindingReports);
    }

    private void PublishBindingReports(IEnumerable<ObservationConfigurationBindingReport> bindingReports)
    {
        foreach (var report in bindingReports)
        {
            SafeEventRaiser.Raise(
                _log,
                () => BindingReported?.Invoke(report),
                "BindingReported callback failed for {ObservationConfigurationKind}. Revision={Revision}, ProjectStableKey={ProjectStableKey}, BuildId={BuildId}",
                report.ObservationConfigurationKind, report.Revision, report.ProjectStableKey, report.BuildId);
        }
    }

    private static ObservationConfigurationValidationError EntryNotFound(string location)
        => new(ObservationConfigurationValidationErrorKind.EntryNotFound, location, null);

    private static bool IsRow(ObservationSetRow row, string projectStableKey, int statementId)
        => row.StatementId == statementId && row.ProjectStableKey == projectStableKey;

    private static int IndexOf<T>(IReadOnlyList<T> items, Func<T, bool> predicate)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (predicate(items[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static IReadOnlyList<T> ReplaceAt<T>(IReadOnlyList<T> items, int index, T item)
    {
        var next = items.ToArray();
        next[index] = item;
        return next;
    }

    private static IReadOnlyList<T> RemoveAt<T>(IReadOnlyList<T> items, int index)
    {
        var next = new List<T>(items);
        next.RemoveAt(index);
        return next;
    }
}
