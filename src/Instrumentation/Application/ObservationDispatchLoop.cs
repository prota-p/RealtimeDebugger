using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Application.Registration;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Application;

/// <summary>Manages the dispatch policy and scheduling to the Observation Channel.</summary>
internal sealed class ObservationDispatchLoop(
    OutboundMessageQueue queue,
    RuntimeObservationEmitter runtimeObservationEmitter,
    WebSocketObservationChannel channel,
    ProjectRuntimeRepository projectRuntimeRepository,
    ProjectRuntimeRegistrationService registrationService,
    ObservationDispatchOptions options,
    TimeProvider timeProvider,
    InstrumentationLog logger) : IAsyncDisposable
{
    private readonly OutboundMessageQueue _queue = queue;
    private readonly RuntimeObservationEmitter _runtimeObservationEmitter = runtimeObservationEmitter;
    private readonly WebSocketObservationChannel _channel = channel;
    private readonly ProjectRuntimeRepository _projectRuntimeRepository = projectRuntimeRepository;
    private readonly ProjectRuntimeRegistrationService _registrationService = registrationService;
    private readonly ObservationDispatchOptions _options = options;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly InstrumentationLog _log = logger;

    private Task? _loopTask;
    private CancellationTokenSource? _cts;
    private int _disposed;

    // TickSeq is a sequence number belonging to the flush cycle. This loop is the only writer (single-writer), so no synchronization is needed.
    private ulong _tickSeq;

    public void Start()
    {
        if (Volatile.Read(ref _disposed) == 1)
            throw new ObjectDisposedException(nameof(ObservationDispatchLoop));

        if (_loopTask != null)
        {
            _log.Warning("ObservationDispatchLoop is already started");
            return;
        }

        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        _log.Information($"ObservationDispatchLoop started with interval: {_options.ExecutionActivityFlushIntervalMs}ms");
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var intervalMs = _options.ExecutionActivityFlushIntervalMs;
        var housekeepingStart = _timeProvider.GetTimestamp();

        while (!ct.IsCancellationRequested)
        {
            var cycleStart = _timeProvider.GetTimestamp();

            // Run before the connection attempt, so that snapshots are released even when the channel is not connected.
            // Jitter in the cycle caused by ConnectAsync blocking is accepted
            RunSnapshotHousekeepingIfDue(ref housekeepingStart);

            try
            {
                // On a new connection (both the first and a reconnect after a brief drop), announce the registrations again before any tick (run id contract).
                // The enqueue order is the send order (FIFO), so announcing at this point arrives before the tick of the same cycle
                var newlyConnected = await _channel.ConnectAsync(ct).ConfigureAwait(false);
                if (newlyConnected)
                {
                    OnNewlyConnected();
                }

                _runtimeObservationEmitter.Emit(++_tickSeq);
                await DispatchQueuedMessagesAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable RTD1801 // The debugger finds a tick that could not be sent as a loss, by the gap in tick numbers
            catch (Exception ex)
#pragma warning restore RTD1801
            {
                _log.Error(ex, "Error in ObservationDispatchLoop");
            }

            var cycleElapsed = _timeProvider.GetElapsedTime(cycleStart);
            _runtimeObservationEmitter.ReportCycle(cycleElapsed, TimeSpan.FromMilliseconds(intervalMs));
            var elapsed = cycleElapsed.TotalMilliseconds;
            var delay = Math.Max(0, intervalMs - elapsed);

            if (delay > 0)
            {
                try
                {
                    await _timeProvider.Delay(TimeSpan.FromMilliseconds(delay), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        _log.Information("ObservationDispatchLoop exited");
    }

    /// <summary>Cleans up, at a low frequency, the snapshot entries of all projects that are disabled or whose activation epoch does not match. Eventually removes stale references published late, after the immediate clear.</summary>
    private void RunSnapshotHousekeepingIfDue(ref long housekeepingStart)
    {
        if (_timeProvider.GetElapsedTime(housekeepingStart).TotalMilliseconds < _options.SnapshotHousekeepingIntervalMs)
        {
            return;
        }

        housekeepingStart = _timeProvider.GetTimestamp();

        try
        {
            foreach (var projectState in _projectRuntimeRepository.GetAll())
            {
                projectState.CleanupInvalidSnapshots();
            }
        }
#pragma warning disable RTD1801 // Cleanup does not carry observed facts
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            _log.Warning(ex, "Snapshot housekeeping failed");
        }
    }

    /// <summary>On a new connection, returns what was undelivered on the previous connection to the front of the send queue, and announces the registrations again ahead of it.</summary>
    /// <remarks>What is resent can include messages that had been delivered. The debugger discards the second copy of a tick by its tick number.</remarks>
    private void OnNewlyConnected()
    {
        var undelivered = _channel.TakeUndelivered();
        if (undelivered.Count > 0)
        {
            _queue.RequeueAtFront(undelivered);
            _log.Information($"Resending messages undelivered on the previous connection: {undelivered.Count}");
        }

        _registrationService.AnnounceRegistrations();

        // It is unknown whether the nodes sent on the previous connection were delivered
        _runtimeObservationEmitter.ResendExecutionNodesFromNow();
    }

    /// <summary>Enqueues the last tick and the end signal when ending. If the signal arrives, the debugger can check whether everything up to the last tick was delivered.</summary>
    /// <remarks>
    /// Nothing that happens after the signal is sent (such as what is written by threads that were waiting for the release of a WaitPoint opened by the end).
    /// That every waiter is released at the end of the run is a promise (fail-open), so the debugger reads it from the end.
    /// </remarks>
    private void EmitFinalTickAndRunEnd()
    {
        try
        {
            _runtimeObservationEmitter.Emit(++_tickSeq);
        }
#pragma warning disable RTD1801 // The last tick is counted as attempted, and the debugger finds the loss by the inconsistency with the end signal
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // This tick is counted as attempted (LastAttemptedTickSeq), and the debugger finds the loss by the inconsistency with the signal.
            _log.Warning(ex, "Failed to emit the final ObservationTick during shutdown");
        }

        _queue.Enqueue(RunEndMessageConverter.Convert(_runtimeObservationEmitter.LastAttemptedTickSeq));
    }

    private async Task DispatchQueuedMessagesAsync(CancellationToken ct)
    {
        if (_queue.IsEmpty)
            return;

        await SendAllAsync(_queue.DequeueAll(), ct, InstrumentationLogLevel.Error,
            "Failed to dispatch message: ").ConfigureAwait(false);
    }

    private async Task FlushRemainingMessagesAsync()
    {
        if (_queue.IsEmpty)
            return;

        try
        {
            // Even when the shutdown flush makes a new connection, announce the registrations before the backlog (the debugger discards messages that come before registration)
            var newlyConnected = await _channel.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
            if (newlyConnected)
            {
                OnNewlyConnected();
            }
        }
#pragma warning disable RTD1801 // Stopping. The debugger records a run whose end signal does not arrive as "disconnected without a signal"
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            _log.Warning(ex, "Failed to connect during shutdown flush");
            return;
        }

        await SendAllAsync(_queue.DequeueAll(), CancellationToken.None, InstrumentationLogLevel.Warning,
            "Failed to flush remaining message during shutdown: ").ConfigureAwait(false);
    }

    /// <summary>Common body of the send loop. On failure, requeues the unsent messages, disconnects, and aborts the loop (normal dispatch and the shutdown flush differ only in the token and the log level).</summary>
    private async Task SendAllAsync(
        List<IProtocolMessage> messages,
        CancellationToken ct,
        InstrumentationLogLevel failureLogLevel,
        string failureMessagePrefix)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            ct.ThrowIfCancellationRequested();

            try
            {
                await _channel.SendAsync(message, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                RequeueMessages(messages, i);
                throw;
            }
#pragma warning disable RTD1801 // What could not be sent is returned to the send queue and resent on the next connection
            catch (Exception ex)
#pragma warning restore RTD1801
            {
                RequeueMessages(messages, i);
                await SafeDisconnectAsync().ConfigureAwait(false);
                _log.Log(failureLogLevel, ex, failureMessagePrefix + message.GetType().Name);
                break;
            }
        }
    }

    private async Task SafeDisconnectAsync()
    {
        try
        {
            await _channel.DisconnectAsync().ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // A failure to disconnect does not discard facts (what could not be sent has been returned to the send queue)
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            _log.Warning(ex, "Failed to disconnect observation channel after dispatch failure");
        }
    }

    /// <summary>Returns what could not be sent to the front of the send queue (sent before anything enqueued later).</summary>
    private void RequeueMessages(IReadOnlyList<IProtocolMessage> messages, int startIndex)
    {
        var remaining = new List<IProtocolMessage>(messages.Count - startIndex);
        for (var i = startIndex; i < messages.Count; i++)
        {
            remaining.Add(messages[i]);
        }

        _queue.RequeueAtFront(remaining);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _cts?.Cancel();

        if (_loopTask != null)
        {
            // netstandard2.0 has no Task.WaitAsync, so wait with a cancellable WhenAny and release the timer if the loop task wins.
            using var timeoutCancellation = new CancellationTokenSource();
            var timeout = _timeProvider.Delay(InstrumentationTimeouts.DispatchLoopShutdown, timeoutCancellation.Token);
            var completedTask = await Task.WhenAny(_loopTask, timeout).ConfigureAwait(false);

            if (completedTask == timeout)
            {
                _log.Warning("ObservationDispatchLoop did not exit within timeout");
            }
            else
            {
                timeoutCancellation.Cancel();
            }
        }

        // The loop has stopped, so this is the only writer of the tick number and the emitter. If it has not fully stopped (we gave up waiting), do not enqueue, because that would race with the emitter.
        if (_loopTask is { IsCompleted: true })
        {
            EmitFinalTickAndRunEnd();
        }

        try
        {
            await FlushRemainingMessagesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Error flushing remaining messages during dispatch loop disposal");
        }

        try
        {
            await _channel.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Warning(ex, "Error disposing observation channel from dispatch loop");
        }

        _cts?.Dispose();
    }
}
