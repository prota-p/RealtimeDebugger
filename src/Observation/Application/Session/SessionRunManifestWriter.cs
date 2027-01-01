using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Service that initializes `.rtd/session/` and writes the run ledger (`session-info.json` = the index of runs / `runs/<run>/run-info.json` = the Run Summary).</summary>
/// <remarks>
/// A run is born at process registration (claiming a run id), so the trigger for writing is the registration event, not a tick.
/// Registration arrives before ticks by contract, so run-info is normally placed before activity / trace-log are written.
/// Registering the same run again (reconnection after a brief drop) is claiming it again: the index of runs does not change (idempotent by run id), and only its run-info is rewritten (the end disappears).
/// retention: runs that ended within the session are never deleted from the index either (configuration-persistence.md「観測事実の run 次元」).
/// </remarks>
internal sealed class SessionRunManifestWriter(
    ILogger<SessionRunManifestWriter> logger,
    DebuggerHostOptions options,
    ISessionFileWriter fileWriter,
    TimeProvider timeProvider)
{
    private readonly ILogger<SessionRunManifestWriter> _log = logger;

    // Protects: _knownRuns, and the write order of session-info / run-info (registrations arrive concurrently from multiple clients).
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    // key = RunId. value is the run folder name and the process snapshot to show in the index.
    private readonly Dictionary<Guid, (string Directory, ObservedProcess Process)> _knownRuns = [];

    // What is not written yet (after a failure it is rewritten at the next chance = the next registration or change of any run, because when the index itself cannot be written, no mark can be placed either).
    private readonly HashSet<Guid> _unwrittenRunInfos = [];
    private readonly HashSet<Guid> _runInfoWrittenOnce = [];
    private bool _indexUnwritten;

    private string _sessionDirectory = string.Empty;
    private DateTimeOffset _sessionStartedAt;
    private bool _enabled;

    // Never write after stopping (so that a fire-and-forget rewrite from a disconnection or mark does not leave files written after the stop). Read inside the gate.
    private volatile bool _stopped;

    /// <summary>Resolves the run folder name (used by the writers when assembling their destinations).</summary>
    public static string ResolveRunDirectoryName(Guid runId, DateTimeOffset runStartedAt)
        => SessionFileLayout.BuildRunDirectoryName(runStartedAt, runId);

    /// <summary>Initializes `.rtd/session/`, and writes session-info with an empty list of runs. The initialization point of the whole session output (call it before the writers).</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var rtdRoot = RtdRootState.Resolve(options);
        if (!rtdRoot.IsAvailable)
        {
            return;
        }

        _sessionDirectory = SessionFileLayout.BuildSessionDirectory(rtdRoot.DirectoryPath!);
        _sessionStartedAt = timeProvider.GetUtcNow();

        // `.rtd/session/` always refers to the current session. Never carry over remains of past sessions.
        await fileWriter.InitializeSessionDirectoryAsync(_sessionDirectory, cancellationToken).ConfigureAwait(false);
        await fileWriter.WriteFileAtomicAsync(
            Path.Combine(_sessionDirectory, SessionFileLayout.SessionInfoFileName),
            SessionManifestFormatter.FormatSessionInfo(_sessionStartedAt, []),
            cancellationToken).ConfigureAwait(false);

        _enabled = true;
        _log.LogInformation("Session output initialized: {SessionDirectory}", _sessionDirectory);
    }

    /// <summary>What run-info has (the list of projects, the marks of observations that could not be put in the record, the end of the run) changed. Rewrites run-info if the run is known.</summary>
    /// <remarks>Projects are added once per registration and marks only once per reason × BuildId, and the end comes once per connection, so rewrites are rare. What failed is rewritten at the next chance.</remarks>
    public async Task OnRunInfoChangedAsync(ObservedProcess process, CancellationToken cancellationToken = default)
    {
        if (!_enabled)
        {
            return;
        }

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_stopped)
            {
                return;
            }

            if (_knownRuns.TryGetValue(process.RunId, out var run))
            {
                _knownRuns[process.RunId] = (run.Directory, process);
                _unwrittenRunInfos.Add(process.RunId);
            }

            await WriteUnwrittenAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Accepts no more writes from here on, and waits for the write in progress to finish. May be called any number of times.</summary>
    public async Task StopAsync()
    {
        _stopped = true;
        // Once the gate is taken, the write in progress has finished. Anything that takes the gate later sees the stop and returns without writing
        await _writeGate.WaitAsync().ConfigureAwait(false);
        _writeGate.Release();
    }

    /// <summary>Reflects a process registration (a run claiming itself) in the run ledger. When it claims again on a reconnection, only run-info is rewritten (the end disappears).</summary>
    /// <remarks>A failure is left in the log and does not stop the registration itself. run-info and the index that could not be written are rewritten at the next chance (the next registration or change of any run).</remarks>
    public async Task OnProcessRegisteredAsync(ObservedProcess process, CancellationToken cancellationToken = default)
    {
        if (!_enabled)
        {
            return;
        }

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_stopped)
            {
                return;
            }

            if (_knownRuns.TryGetValue(process.RunId, out var known))
            {
                // The Run Summary is immutable for the lifetime of the process, so the index is not rewritten.
                _knownRuns[process.RunId] = (known.Directory, process);
            }
            else
            {
                _knownRuns[process.RunId] = (ResolveRunDirectoryName(process.RunId, process.RunStartedAt), process);
                _indexUnwritten = true;
            }

            _unwrittenRunInfos.Add(process.RunId);
            await WriteUnwrittenAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Writes the run-info and index not written yet (call inside the gate). Places run-info first and then lists it in the index (what the index points to is never missing).
    /// Only runs whose run-info has been written at least once are listed in the index. What could not be written is kept and rewritten at the next chance (a failed write of the ledger never fails a registration).
    /// </summary>
    private async Task WriteUnwrittenAsync(CancellationToken cancellationToken)
    {
        foreach (var runId in _unwrittenRunInfos.ToList())
        {
            var (directory, process) = _knownRuns[runId];
            try
            {
                await fileWriter.WriteFileAtomicAsync(
                    Path.Combine(_sessionDirectory, SessionFileLayout.RunsDirectoryName, directory, SessionFileLayout.RunInfoFileName),
                    SessionManifestFormatter.FormatRunInfo(process),
                    cancellationToken).ConfigureAwait(false);
                _unwrittenRunInfos.Remove(runId);
                if (_runInfoWrittenOnce.Add(runId))
                {
                    _indexUnwritten = true;
                }
            }
#pragma warning disable RTD1801 // run-info is rewritten at the next registration or change. The source of truth is in the debugger, and the Control API answers from it
            catch (Exception ex)
#pragma warning restore RTD1801
            {
                _log.LogWarning(ex, "Failed to write run-info; it is retried on the next registration or change: RunId={RunId}", runId);
            }
        }

        if (!_indexUnwritten)
        {
            return;
        }

        try
        {
            await fileWriter.WriteFileAtomicAsync(
                Path.Combine(_sessionDirectory, SessionFileLayout.SessionInfoFileName),
                SessionManifestFormatter.FormatSessionInfo(_sessionStartedAt, _knownRuns.Where(run => _runInfoWrittenOnce.Contains(run.Key)).Select(run => run.Value)),
                cancellationToken).ConfigureAwait(false);
            _indexUnwritten = _runInfoWrittenOnce.Count < _knownRuns.Count;
            _log.LogInformation("Run index written: Runs={RunCount}", _runInfoWrittenOnce.Count);
        }
#pragma warning disable RTD1801 // The index is rewritten at the next registration or change. The source of truth is in the debugger, and the Control API answers from it
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            _log.LogWarning(ex, "Failed to write the run index; it is retried on the next registration or change");
        }
    }
}
