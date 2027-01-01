using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Persistence of the Observation Configuration. At startup, reads back the files of the Observation Sets (one file per set) and the file of the configuration outside the sets; on every change, writes them out with a debounce.</summary>
/// <remarks>
/// The files are not the SoT. The load at startup enters the registry as an ordinary whole replacement (Revision 1); after that, <see cref="ObservationConfigurationService.ObservationConfigurationChanged"/>
/// triggers writing only the latest snapshot (versions in between are discarded). Only the files of sets whose content changed are written, and the files of sets that no longer exist are deleted.
/// Only files read or written in this launch are deleted. The load is all-or-nothing. Manual edits to the files while running are not watched.
/// </remarks>
internal sealed class ObservationConfigurationPersistence(
    ILogger<ObservationConfigurationPersistence> logger,
    DebuggerHostOptions options,
    ObservationConfigurationService configurationService,
    IObservationConfigurationFileStore fileStore,
    TimeProvider timeProvider)
{
    private readonly ILogger _log = logger;
    private readonly DebuggerHostOptions _options = options;
    private readonly ObservationConfigurationService _observationConfigurationService = configurationService;
    private readonly IObservationConfigurationFileStore _fileStore = fileStore;
    private readonly TimeProvider _timeProvider = timeProvider;

    // Protects: transitions of _accepting / _pending / _timer / _writeChain.
    // Does not protect: file I/O (the serialization by _writeChain keeps the order) and _lastFailure (only replaces a reference).
    private readonly Lock _lifecycleGate = new();

    private string? _setsDirectory;
    private string? _currentSetFilePath;
    private string? _screenshotsFilePath;
    private ITimer? _timer;
    private bool _accepting;
    private ObservationConfigurationSnapshot? _pending;

    // Writes are serialized by the chain. Each write absorbs its exceptions internally, so the chain does not fail.
    private Task _writeChain = Task.CompletedTask;

    // Read and written only on the chain (StartAsync sets it before the chain starts).
    private long _lastWrittenRevision;

    // Id of each set read or written in this launch → content of its file (normalized form). Read and written only on the chain.
    private readonly Dictionary<string, string> _writtenSets = new(StringComparer.Ordinal);

    // Content of each file of the configuration outside the sets, read or written in this launch. null if there is none. Read and written only on the chain.
    private string? _writtenCurrentSet;
    private string? _writtenScreenshots;

    private ObservationConfigurationPersistenceFailure? _lastFailure;

    public ObservationConfigurationPersistenceState State
        => _setsDirectory == null ? ObservationConfigurationPersistenceState.Disabled : new(_setsDirectory, Volatile.Read(ref _lastFailure));

    /// <summary>The persistence state (the last failure) changed. Raised both when a failure is recorded and when the next success clears it. A load failure happens before anyone subscribes (at startup), so get it from the read port.</summary>
    public event Action<ObservationConfigurationPersistenceState>? StateChanged;

    /// <summary>Reads the files back into the registry, and starts writing out subsequent changes. ct aborts startup.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Without an output folder, persistence is disabled too (refers to the same single state as session output, Freeze, and the Recording list).
        var rtdRoot = RtdRootState.Resolve(_options);
        if (!rtdRoot.IsAvailable)
        {
            _log.LogInformation("Configuration persistence is disabled (the .rtd root is not set).");
            return;
        }

        if (_options.ObservationConfigurationWriteDebounce <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DebuggerHostOptions.ObservationConfigurationWriteDebounce),
                _options.ObservationConfigurationWriteDebounce,
                "ObservationConfigurationWriteDebounce must be positive.");
        }

        _setsDirectory = ObservationConfigurationFileLayout.ResolveSetsDirectory(rtdRoot.DirectoryPath!);
        _currentSetFilePath = ObservationConfigurationFileLayout.ResolveCurrentSetFilePath(rtdRoot.DirectoryPath!);
        _screenshotsFilePath = ObservationConfigurationFileLayout.ResolveScreenshotsFilePath(rtdRoot.DirectoryPath!);
        await LoadAsync(_setsDirectory, cancellationToken).ConfigureAwait(false);

        lock (_lifecycleGate)
        {
            _timer = _timeProvider.CreateTimer(OnDebounceElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _accepting = true;
        }

        // Subscribe after the read-back (LoadAsync above), so that its ObservationConfigurationChanged does not turn into a write.
        _observationConfigurationService.ObservationConfigurationChanged += OnObservationConfigurationChanged;
    }

    /// <summary>Stops writing and flushes the changes not yet written. ct is not used (the flush is not aborted, so that the most recent change is not lost).</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _observationConfigurationService.ObservationConfigurationChanged -= OnObservationConfigurationChanged;

        ITimer? timer;
        Task writeChain;
        lock (_lifecycleGate)
        {
            _accepting = false;
            timer = _timer;
            _timer = null;
            if (_pending != null)
            {
                _writeChain = ChainWriteAsync(_writeChain, _pending);
                _pending = null;
            }

            writeChain = _writeChain;
        }

        if (timer != null)
        {
            await timer.DisposeAsync().ConfigureAwait(false);
        }

        await writeChain.ConfigureAwait(false);
    }

    private async Task LoadAsync(string setsDirectory, CancellationToken cancellationToken)
    {
        var sets = new List<ObservationSet>();
        string? currentSetId = null;
        IReadOnlyList<ScreenshotEntry>? screenshots = null;
        try
        {
            foreach (var filePath in await _fileStore.ListFilesAsync(setsDirectory, ObservationConfigurationFileLayout.SetFileExtension, cancellationToken).ConfigureAwait(false))
            {
                var setId = Path.GetFileNameWithoutExtension(filePath);
                var file = await _fileStore.ReadAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (!file.TryGetValue(out var content))
                {
                    continue;
                }

                var deserialized = ObservationConfigurationFileSerializer.Deserialize(setId, content);
                if (!deserialized.TryGetValue(out var set))
                {
                    ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind.Load, deserialized.Reason);
                    return;
                }

                sets.Add(set);
            }

            var currentSetFile = await _fileStore.ReadAsync(_currentSetFilePath!, cancellationToken).ConfigureAwait(false);
            if (currentSetFile.TryGetValue(out var currentSetContent))
            {
                var deserialized = ObservationConfigurationFileSerializer.DeserializeCurrentSet(currentSetContent);
                if (!deserialized.TryGetValue(out currentSetId))
                {
                    ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind.Load, deserialized.Reason);
                    return;
                }
            }

            var screenshotsFile = await _fileStore.ReadAsync(_screenshotsFilePath!, cancellationToken).ConfigureAwait(false);
            if (screenshotsFile.TryGetValue(out var screenshotsContent))
            {
                var deserialized = ObservationConfigurationFileSerializer.DeserializeScreenshots(screenshotsContent);
                if (!deserialized.TryGetValue(out screenshots))
                {
                    ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind.Load, deserialized.Reason);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind.Load, $"read failed: {ex.Message}");
            return;
        }

        if (sets.Count == 0 && currentSetId == null && screenshots == null)
        {
            _log.LogInformation("No configuration file found; starting with no configuration. {SetsDirectory}", setsDirectory);
            return;
        }

        var loaded = AcceptedObservationConfiguration.FromSets(sets, currentSetId ?? ObservationSet.DefaultId, screenshots);
        var acceptance = await _observationConfigurationService.ReplaceAllAsync(_ => loaded, cancellationToken).ConfigureAwait(false);
        if (!acceptance.IsAccepted)
        {
            var details = string.Join("; ", acceptance.ValidationErrors.Select(e => $"{e.Location}: {e.Kind}"));
            ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind.Load, $"invalid configuration: {details}");
            return;
        }

        foreach (var set in sets)
        {
            _writtenSets[set.Id] = ObservationConfigurationFileSerializer.Serialize(set);
        }

        // If the file named a set without a file as the current set, the content of the file differs from the result of reading it (corrected to `default`).
        // Remembering it as "same as written" would leave it uncorrected, so remember a value that matches no write, and correct it at the next write.
        if (currentSetId != null)
        {
            _writtenCurrentSet = loaded.CurrentSetId == currentSetId
                ? ObservationConfigurationFileSerializer.SerializeCurrentSet(loaded)
                : string.Empty;
        }

        if (screenshots != null)
        {
            _writtenScreenshots = ObservationConfigurationFileSerializer.SerializeScreenshots(loaded);
        }

        _lastWrittenRevision = acceptance.Revision;
        _log.LogInformation(
            "Configuration loaded from {SetsDirectory}: {SetCount} set(s), CurrentSet={CurrentSetId}, Revision={Revision}",
            setsDirectory,
            sets.Count,
            loaded.CurrentSetId,
            acceptance.Revision);
    }

    private void OnObservationConfigurationChanged(ObservationConfigurationSnapshot snapshot)
    {
        lock (_lifecycleGate)
        {
            if (!_accepting)
            {
                return;
            }

            _pending = snapshot;
            _timer!.Change(_options.ObservationConfigurationWriteDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        lock (_lifecycleGate)
        {
            if (!_accepting || _pending == null)
            {
                return;
            }

            _writeChain = ChainWriteAsync(_writeChain, _pending);
            _pending = null;
        }
    }

    private async Task ChainWriteAsync(Task previous, ObservationConfigurationSnapshot snapshot)
    {
        await previous.ConfigureAwait(false);
        await WriteAsync(snapshot).ConfigureAwait(false);
    }

    private async Task WriteAsync(ObservationConfigurationSnapshot snapshot)
    {
        if (snapshot.Revision <= _lastWrittenRevision)
        {
            return;
        }

        try
        {
            // Writes are not aborted, including the flush at stop (the most recent change must not be lost).
            // A `default` still as created has no file (the set always exists, so the absence of the file represents an empty `default`).
            var persisted = snapshot.Accepted.Sets.Values.Where(set => !IsFileless(set)).ToList();
            foreach (var set in persisted)
            {
                var content = ObservationConfigurationFileSerializer.Serialize(set);
                if (_writtenSets.TryGetValue(set.Id, out var written) && written == content)
                {
                    continue;
                }

                await _fileStore.WriteAtomicAsync(ObservationConfigurationFileLayout.SetFilePath(_setsDirectory!, set.Id), content, CancellationToken.None).ConfigureAwait(false);
                _writtenSets[set.Id] = content;
            }

            foreach (var removedId in _writtenSets.Keys.Where(id => persisted.All(set => set.Id != id)).ToArray())
            {
                await _fileStore.DeleteAsync(ObservationConfigurationFileLayout.SetFilePath(_setsDirectory!, removedId), CancellationToken.None).ConfigureAwait(false);
                _writtenSets.Remove(removedId);
            }

            // While the current set is `default`, and while there is no `Screenshot`, there is no file (its absence represents that state).
            var accepted = snapshot.Accepted;
            _writtenCurrentSet = await WriteOutsideSetsAsync(
                _currentSetFilePath!,
                accepted.CurrentSetId == ObservationSet.DefaultId ? null : ObservationConfigurationFileSerializer.SerializeCurrentSet(accepted),
                _writtenCurrentSet).ConfigureAwait(false);
            _writtenScreenshots = await WriteOutsideSetsAsync(
                _screenshotsFilePath!,
                accepted.Screenshots.Count == 0 ? null : ObservationConfigurationFileSerializer.SerializeScreenshots(accepted),
                _writtenScreenshots).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind.Save, $"write failed: {ex.Message}");
            return;
        }

        _lastWrittenRevision = snapshot.Revision;
        if (Interlocked.Exchange(ref _lastFailure, null) != null)
        {
            RaiseStateChanged();
        }
        _log.LogDebug("Configuration written to {SetsDirectory}. Revision={Revision}", _setsDirectory, snapshot.Revision);
    }

    /// <summary>Brings one file of the configuration outside the sets to <paramref name="content"/> (null removes the file), and returns what is now written.</summary>
    private async Task<string?> WriteOutsideSetsAsync(string filePath, string? content, string? written)
    {
        if (content == written)
        {
            return written;
        }

        if (content == null)
        {
            await _fileStore.DeleteAsync(filePath, CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            await _fileStore.WriteAtomicAsync(filePath, content, CancellationToken.None).ConfigureAwait(false);
        }

        return content;
    }

    private static bool IsFileless(ObservationSet set) => set.Id == ObservationSet.DefaultId && set.IsPristine;

    [Governance.MarkSink]
    private void ReportPersistenceFailed(ObservationConfigurationPersistenceFailureKind kind, string message)
    {
        Volatile.Write(ref _lastFailure, new ObservationConfigurationPersistenceFailure(kind, message, _timeProvider.GetUtcNow()));
        _log.LogWarning("Configuration persistence {Kind} failed: {SetsDirectory}: {Message}", kind, _setsDirectory, message);
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
        => SafeEventRaiser.Raise(_log, () => StateChanged?.Invoke(State), "StateChanged callback failed: {SetsDirectory}", _setsDirectory);
}
