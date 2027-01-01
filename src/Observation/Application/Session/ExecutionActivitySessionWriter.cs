using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Domain.Models.ExecutionActivity;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Sink service that writes the Layer 1 Execution Facts (Execution Activity) to `.rtd/session/runs/&lt;run&gt;/projects/&lt;folder of the Key&gt;/&lt;BuildId&gt;/` (Execution Facts as Text).</summary>
/// <remarks>
/// It is purely a projection of the observed state and holds no history. Inside the tick window it only takes a copy of the Layer 1 state; serialization and IO are done in a single consumer task.
/// Only the latest snapshot needs to be on disk, so an unwritten snapshot is replaced with the latest one per run × build (latest-only coalescing).
/// The written position advances only after IO succeeds, so an old snapshot never overwrites a newer file, and a failure is retried at the next tick.
/// It writes only to the folder of its own run × build (configuration-persistence.md「観測事実の識別子と名前」).
/// </remarks>
internal sealed class ExecutionActivitySessionWriter(
    ILogger<ExecutionActivitySessionWriter> logger,
    DebuggerHostOptions options,
    ISessionFileWriter fileWriter,
    TimeProvider timeProvider,
    ISessionOutputGapReporter? sessionOutputGapReporter = null) : IObservationTickCallback, IAsyncDisposable
{
    // Minimum write interval per project. A tempo of seconds is enough for an AI reading during execution, so it is not written every tick.
    private static readonly TimeSpan WriteInterval = TimeSpan.FromSeconds(1);

    private readonly ILogger<ExecutionActivitySessionWriter> _log = logger;

    // Protects: transitions of _acceptingWrites / _started / _disposed / _signal.
    // Does not protect: the anchors of _runProjectStates (touched only from the single thread of the tick consumer). The dirty set and the committed positions (_pendingGate protects them).
    private readonly Lock _lifecycleGate = new();

    // Protects: mutable state shared by the tick thread and the consumer (_dirtyActivities / _writeInProgress, and LastWriteAt / LastWrittenMaxHitSeq of RunProjectSessionState).
    // Does not protect: the lifecycle flags (_lifecycleGate protects them). The anchors of RunProjectSessionState (only for the tick thread).
    private readonly Lock _pendingGate = new();

    // Protects: running the body of DisposeAsync once, and later calls waiting for its completion.
    private readonly SemaphoreSlim _disposeGate = new(1, 1);

    // The body of latest-only coalescing. key = (RunId, BuildId). Only the latest one unwritten snapshot of the same run × build always remains.
    private readonly Dictionary<(Guid RunId, Guid BuildId), PendingActivityWrite> _dirtyActivities = [];

    // Only for the tick consumer thread (no lock needed). key = (RunId, BuildId). The state of ended runs is not deleted either (the same policy as retention; the count is bounded by runs × builds).
    private readonly Dictionary<(Guid RunId, Guid BuildId), RunProjectSessionState> _runProjectStates = [];

    // The writer loop stopped with an unexpected failure. Projects of later ticks become marks on the run (only once each, by the already-reported set only for the tick thread).
    private volatile bool _consumerStopped;
    private readonly HashSet<(Guid RunId, Guid BuildId)> _reportedAfterConsumerStopped = [];

    // Only for the consumer. The part of the batch being written that is not finished yet (if the loop stops, they become marks as not written).
    private ArraySegment<PendingActivityWrite> _writesInProgress = [];

    private Channel<byte>? _signal;
    private Task? _consumerTask;
    private bool _writeInProgress;
    private string _sessionDirectory = string.Empty;
    private bool _acceptingWrites;
    private bool _started;
    private bool _disposed;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException("Execution activity session writer is already started.");
            }

            _started = true;
        }

        var rtdRoot = RtdRootState.Resolve(options);
        if (!rtdRoot.IsAvailable)
        {
            return Task.CompletedTask;
        }

        _sessionDirectory = SessionFileLayout.BuildSessionDirectory(rtdRoot.DirectoryPath!);

        // One writer (the tick thread) and one reader (the consumer). The content is only a signal; _dirtyActivities holds what to write.
        // Capacity 1 + DropWrite: accumulating signals has no meaning, and if there is one unprocessed signal the consumer always goes to look at all of dirty.
        var signal = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.DropWrite,
        });

        lock (_lifecycleGate)
        {
            _signal = signal;
            _acceptingWrites = true;
        }

        _consumerTask = ConsumeAsync(signal.Reader);
        _log.LogInformation("Execution facts session output started: {SessionDirectory}", _sessionDirectory);
        return Task.CompletedTask;
    }

    public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
    {
        Channel<byte>? signal;
        lock (_lifecycleGate)
        {
            if (!_acceptingWrites)
            {
                return;
            }

            signal = _signal;
        }

        if (signal == null)
        {
            return;
        }

        var runId = observationTickUpdate.RunId;
        if (!_consumerStopped)
        {
            var runDirectoryName = SessionFileLayout.BuildRunDirectoryName(observationTickUpdate.RunStartedAt, runId);
            foreach (var projectActivity in observationTickUpdate.EnumerateProjectActivities())
            {
                HandleProjectActivity(projectActivity, runId, runDirectoryName, observationTickUpdate.ProcessId);
            }
        }

        // Look after placing: what was placed before the writer stops is taken over and made into marks when the writer stops.
        if (_consumerStopped)
        {
            ReportTickAfterConsumerStopped(observationTickUpdate);
            return;
        }

        lock (_pendingGate)
        {
            // Wake it every tick if anything is left unwritten (including what was not committed because of the previous IO failure).
            if (_dirtyActivities.Count == 0)
            {
                return;
            }
        }

        signal.Writer.TryWrite(0);
    }

    private void HandleProjectActivity(ObservationTickProjectActivity activity, Guid runId, string runDirectoryName, int? processId)
    {
        var stateKey = (runId, activity.BuildId);
        if (!_runProjectStates.TryGetValue(stateKey, out var state))
        {
            // Assemble the destination only once per run × build (no normalization per tick). Projects without a key are also written, under `_unkeyed`.
            var filePath = SessionFileLayout.TryBuildRunProjectRelativePath(activity.InstrumentationMap.ProjectStableKey, activity.BuildId, out var relativePath)
                           && SessionFileLayout.TryResolveRunProjectDirectory(_sessionDirectory, runDirectoryName, relativePath, out var projectDirectory)
                ? Path.Combine(projectDirectory, SessionFileLayout.ExecutionActivityFileName)
                : null;
            if (filePath == null)
            {
                // The key points outside. Registration validates the Map, so this is normally not reached (a second line of defense). Never write outside the session.
                // The record on the screen has it, so make it a mark on the run for readers of the file (state is created only once, so once per run × build).
                sessionOutputGapReporter?.ReportNotWrittenToSession(
                    runId, activity.BuildId, activity.InstrumentationMap.ProjectName,
                    "The project's ProjectStableKey does not resolve inside the session directory, so its execution activity is not written.");
            }

            // Make the first tick observed in the run the anchor of the meta (startedAt / the starting point for measuring tickMs).
            state = new RunProjectSessionState(activity.TickSeq, activity.Timestamp, filePath);
            _runProjectStates[stateKey] = state;
        }

        if (state.FilePath is not { } executionActivityFilePath)
        {
            return;
        }

        var maxHitSeq = ComputeMaxLastHitSeq(activity);
        var now = timeProvider.GetUtcNow();

        lock (_pendingGate)
        {
            var pendingMaxHitSeq = _dirtyActivities.TryGetValue(stateKey, out var pending) ? pending.MaxHitSeq : (ulong?)null;
            if (maxHitSeq == state.LastWrittenMaxHitSeq || maxHitSeq == pendingMaxHitSeq)
            {
                // If the maximum last-hit TickSeq is the same as what is written / waiting to be written, there are no new facts.
                return;
            }

            if (state.LastWriteAt != null && now - state.LastWriteAt < WriteInterval)
            {
                // The interval is measured from "the last successful write" (a failed write does not consume the interval).
                return;
            }
        }

        // Inside the window, only take the copy. Serialization is done in the consumer.
        var snapshot = activity.CaptureActivitySnapshot(processId);
        lock (_pendingGate)
        {
            _dirtyActivities[stateKey] = new PendingActivityWrite(
                state,
                runId,
                activity.BuildId,
                activity.InstrumentationMap.ProjectName,
                executionActivityFilePath,
                snapshot,
                state.FirstTickAt,
                state.FirstTickSeq,
                maxHitSeq);
        }
    }

    private static ulong ComputeMaxLastHitSeq(ObservationTickProjectActivity activity)
    {
        var maxHitSeq = 0ul;
        foreach (var (_, lastHitSeq) in activity.EnumerateFiles())
        {
            maxHitSeq = Math.Max(maxHitSeq, lastHitSeq);
        }

        return maxHitSeq;
    }

    private async Task ConsumeAsync(ChannelReader<byte> reader)
    {
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (reader.TryRead(out _))
                {
                }

                await RunPendingWritesAsync().ConfigureAwait(false);
            }

            // Channel completed = the final stage of the stop drain. Finish only after writing all accepted dirty.
            await RunPendingWritesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // When the loop stops, execution-activity stays old from then on (observation and the record on the screen continue). Leave the marks first, so that readers of the file can notice it is old.
            ReportConsumerStopped();
            _log.LogError(ex, "Execution activity session consumer loop failed");
        }
    }

    private const string ConsumerStoppedDetail =
        "The execution activity writer stopped after an unexpected failure; the file is not updated from here on.";

    /// <summary>
    /// The writer loop stopped. Makes the projects of the snapshots left unwritten (the batch being written, and the batch still placed) marks on the run.
    /// Later ticks are not placed; the tick thread makes a mark per project (<see cref="ReportTickAfterConsumerStopped"/>).
    /// </summary>
    [Governance.LeavesMark]
    private void ReportConsumerStopped()
    {
        _consumerStopped = true;

        List<PendingActivityWrite> unwritten = [.. _writesInProgress];
        _writesInProgress = [];
        lock (_pendingGate)
        {
            unwritten.AddRange(_dirtyActivities.Values);
            _dirtyActivities.Clear();
            _writeInProgress = false;
        }

        foreach (var write in unwritten.DistinctBy(write => (write.RunId, write.BuildId)))
        {
            sessionOutputGapReporter?.ReportNotWrittenToSession(write.RunId, write.BuildId, write.ProjectName, ConsumerStoppedDetail);
        }
    }

    private void ReportTickAfterConsumerStopped(ObservationTickUpdate observationTickUpdate)
    {
        foreach (var activity in observationTickUpdate.EnumerateProjectActivities())
        {
            var stateKey = (observationTickUpdate.RunId, activity.BuildId);

            // A project without a destination was already made a mark when the destination was decided.
            if (_runProjectStates.TryGetValue(stateKey, out var state) && state.FilePath == null)
            {
                continue;
            }

            if (_reportedAfterConsumerStopped.Add(stateKey))
            {
                sessionOutputGapReporter?.ReportNotWrittenToSession(
                    observationTickUpdate.RunId, activity.BuildId, activity.InstrumentationMap.ProjectName, ConsumerStoppedDetail);
            }
        }
    }

    private async Task RunPendingWritesAsync()
    {
        while (true)
        {
            PendingActivityWrite[] activityWrites;
            lock (_pendingGate)
            {
                if (_dirtyActivities.Count == 0)
                {
                    _writeInProgress = false;
                    return;
                }

                activityWrites = [.. _dirtyActivities.Values];
                _dirtyActivities.Clear();
                _writeInProgress = true;
            }

            for (var index = 0; index < activityWrites.Length; index++)
            {
                var activityWrite = activityWrites[index];
                _writesInProgress = new ArraySegment<PendingActivityWrite>(activityWrites, index, activityWrites.Length - index);
                try
                {
                    await WriteActivityAsync(activityWrite).ConfigureAwait(false);
                }
#pragma warning disable RTD1801 // The written position does not advance, so it is rewritten at the next tick. The as-of of the file tells "up to here"
                catch (Exception ex)
#pragma warning restore RTD1801
                {
                    // Never stop the loop because of an unexpected failure (stopping it would leave all later execution-activity old).
                    // It is not committed, so the same facts become dirty again at the next tick. The as-of of the file's meta tells "up to here".
                    _log.LogError(ex, "Failed to write execution activity: {FilePath}", activityWrite.FilePath);
                }
            }

            _writesInProgress = [];
        }
    }

    private async Task WriteActivityAsync(PendingActivityWrite write)
    {
        var content = ExecutionActivityJsonlFormatter.Format(write.Snapshot, write.RunId, write.FirstTickAt, write.FirstTickSeq);
        if (!await TryWriteAsync(write.FilePath, content).ConfigureAwait(false))
        {
            // Not committing keeps the written position as it is, and the same facts become dirty again at the next tick (a retry).
            return;
        }

        lock (_pendingGate)
        {
            write.State.LastWrittenMaxHitSeq = write.MaxHitSeq;
            write.State.LastWriteAt = timeProvider.GetUtcNow();
        }
    }

    private async Task<bool> TryWriteAsync(string filePath, string content)
    {
        try
        {
            // So as not to end half-written in the drain at stop, the write itself is never canceled and is carried through.
            await fileWriter.WriteFileAtomicAsync(filePath, content, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
#pragma warning disable RTD1801 // Returns false and does not advance the written position, so it is rewritten at the next tick
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // Never stop observation because of a write failure. It is retried by the write at the next tick.
            _log.LogWarning(ex, "Failed to write session output file: {FilePath}", filePath);
            return false;
        }
    }

    /// <summary>For tests: waits until the consumer has processed all dirty writes (including the commit after IO succeeds).</summary>
    internal async Task WaitForPendingWritesAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_pendingGate)
            {
                if (_dirtyActivities.Count == 0 && !_writeInProgress)
                {
                    return;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _disposeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            Channel<byte>? signal;
            lock (_lifecycleGate)
            {
                // Close the entrance first. Later ticks cannot create writes.
                _acceptingWrites = false;
                signal = _signal;
            }

            signal?.Writer.TryComplete();
            if (_consumerTask != null)
            {
                // The consumer completes only after writing all accepted dirty (drain).
                await _consumerTask.ConfigureAwait(false);
            }

            lock (_lifecycleGate)
            {
                _disposed = true;
            }
        }
        finally
        {
            _disposeGate.Release();
        }
    }

    /// <summary>Unwritten snapshot of one run × one build for the consumer to write. Replaced as a whole by a later arrival of the same key (latest-only).</summary>
    private sealed record PendingActivityWrite(
        RunProjectSessionState State,
        Guid RunId,
        Guid BuildId,
        string? ProjectName,
        string FilePath,
        ExecutionActivitySnapshot Snapshot,
        DateTimeOffset FirstTickAt,
        ulong FirstTickSeq,
        ulong MaxHitSeq);

    private sealed class RunProjectSessionState(ulong firstTickSeq, DateTimeOffset firstTickAt, string? filePath)
    {
        // Only for the tick consumer thread. Anchor of the first tick observed in the run (never carried over across runs).
        public ulong FirstTickSeq { get; } = firstTickSeq;
        public DateTimeOffset FirstTickAt { get; } = firstTickAt;

        // Destination (null = not written, if the key does not stay under the session). Decided only once, at creation.
        public string? FilePath { get; } = filePath;

        // Under _pendingGate. The consumer advances them only after IO succeeds (the tick thread reads them to judge whether the next write is needed).
        public DateTimeOffset? LastWriteAt;
        public ulong LastWrittenMaxHitSeq;
    }
}
