using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.Messages;
using System.Threading.Channels;

namespace RealtimeDebugger.Observation.Application.ObservationTick;

/// <summary>Processes the ticks and end signals received from connections, and the handling after disconnections, in arrival order in a single loop.</summary>
/// <remarks>
/// Never silent on failure. The processor turns the loss of a tick or signal into a mark on the run. What is caught here is a failure that could not even leave that mark, and a failure of the handling after a disconnection (which puts the run end);
/// these become a Notice addressed to the run, as an internal inconsistency. When the loop stops, no tick is recorded from then on, so marks are put on all registered runs and on the runs of ticks that arrive later.
/// </remarks>
internal sealed class ObservationTickPipeline(
    ILogger<ObservationTickPipeline> logger,
    ObservationTickProcessor processor,
    ProcessRepository processRepository,
    UnrecordedObservationReporter unrecordedObservationReporter,
    NoticeStore notices)
{
    // The backpressure policy is bounded + Wait (drops no ticks; when processing cannot keep up, makes the receiving side wait to convey backpressure).
    // 1024 is a buffer that can absorb tens of seconds of ticks from all connected processes (10 Hz by default) even if processing is delayed.
    private const int ObservationTickQueueCapacity = 1024;

    private const string FailureSite = "observation tick processing";

    private readonly ILogger<ObservationTickPipeline> _log = logger;
    private readonly ObservationTickProcessor _processor = processor;

    // Protects: lifecycle transitions of _channel / _processingTask (mutual exclusion of Start / Stop).
    // Does not protect: reads and writes inside the channel (Channel synchronizes itself). EnqueueAsync does not take the gate and reads a volatile snapshot.
    private readonly Lock _lifecycleGate = new();
    private volatile Channel<ObservationTickEnvelope>? _channel;
    private Task? _processingTask;

    // The loop stopped because of an unexpected failure (the queue is closed). Turn what arrives afterwards into marks, distinct from a queue closed by a stop.
    private volatile bool _processingStopped;

    public void Start()
    {
        lock (_lifecycleGate)
        {
            if (_channel != null)
            {
                throw new InvalidOperationException("Observation tick processing is already started.");
            }

            var options = new BoundedChannelOptions(ObservationTickQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            };

            var channel = Channel.CreateBounded<ObservationTickEnvelope>(options);
            _channel = channel;
            _processingTask = ProcessLoopAsync(channel);
        }
    }

    public void SetObservationTickCallback(IObservationTickCallback? callback)
    {
        _processor.SetObservationTickCallback(callback);
    }

    /// <summary>The connection (client) represents the sending process, so the client id is enqueued together with the message.</summary>
    public ValueTask EnqueueAsync(Guid clientId, ObservationTickMessage message, CancellationToken cancellationToken = default)
    {
        // Lines emitted on every tick are Trace (do not fill the Debug log with tick lines).
        _log.LogTrace("Received observation tick: ClientId={ClientId}, ProjectCount={ProjectCount}, TraceEventCount={TraceEventCount}, TickSeq={TickSeq}",
            clientId, message.ExecutionActivitySnapshots.Count, message.TraceEvents.Count, message.TickSeq);

        return WriteAsync(new ObservationTickEnvelope(clientId, message, null, null), cancellationToken);
    }

    /// <summary>Processes the end signal after the ticks that arrived earlier from the same connection (to compare the number in the signal with the last received number).</summary>
    public ValueTask EnqueueRunEndAsync(Guid clientId, RunEndMessage message, CancellationToken cancellationToken = default)
        => WriteAsync(new ObservationTickEnvelope(clientId, null, message, null), cancellationToken);

    /// <summary>
    /// Does the handling after a disconnection after the ticks and signal received from that connection (doing it earlier would make the last tick one from "a connection whose run is unknown", and would decide how the run ended before the signal).
    /// If stopped, does it now.
    /// </summary>
    public void EnqueueDisconnected(Guid clientId, Action handleDisconnected)
    {
        var channel = _channel;
        var envelope = new ObservationTickEnvelope(clientId, null, null, handleDisconnected);
        if (channel == null)
        {
            HandleDisconnected(clientId, handleDisconnected);
            return;
        }

        if (!channel.Writer.TryWrite(envelope))
        {
            // If full, wait for space and enqueue (does not block the receive loop). If closed, do it now.
            _ = WriteOrHandleAsync(channel, envelope, handleDisconnected);
        }
    }

    private async Task WriteOrHandleAsync(Channel<ObservationTickEnvelope> channel, ObservationTickEnvelope envelope, Action handleDisconnected)
    {
        try
        {
            await channel.Writer.WriteAsync(envelope).ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // Handling after a disconnection that could not be enqueued to the closed queue is done here and now (HandleDisconnected turns a failure into a mark)
        catch (ChannelClosedException)
#pragma warning restore RTD1801
        {
            HandleDisconnected(envelope.ClientId, handleDisconnected);
        }
    }

    private async ValueTask WriteAsync(ObservationTickEnvelope envelope, CancellationToken cancellationToken)
    {
        var channel = _channel;
        var clientId = envelope.ClientId;
        if (channel == null)
        {
            _log.LogWarning("Observation tick queue is not initialized. Dropping an observation queue item for ClientId={ClientId}", clientId);
            return;
        }

        // Enqueue what has already been received even when racing with the stop of receiving (cancellation of the token). If there is space, enqueue without looking at the token; only when full does the token abort the wait.
        if (channel.Writer.TryWrite(envelope))
        {
            return;
        }

        try
        {
            await channel.Writer.WriteAsync(envelope, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException) when (_processingStopped)
        {
            ReportNotProcessed(envelope);
        }
#pragma warning disable RTD1801 // Arrived after the stop. Outside the scope of the recording promise (the catch above turns what arrives when the loop stopped into marks)
        catch (ChannelClosedException)
#pragma warning restore RTD1801
        {
            _log.LogDebug("Observation tick queue is closed. Dropping an observation queue item for ClientId={ClientId}", clientId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Cancellation caused by a stop or disconnection is not an enqueue failure, so propagate it without converting it to an error.
            throw;
        }
        catch (Exception ex)
        {
            _log.LogError(ex,
                "Failed to enqueue an observation queue item for ClientId={ClientId}. Processing cannot continue for this item.",
                clientId);
            throw;
        }
    }

    /// <summary>Closes the entrance, waits for the accepted ticks to be processed, and stops. ct is used only to abort the drain wait; the stop itself always runs to completion.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Channel<ObservationTickEnvelope>? channel;
        Task? processingTask;
        lock (_lifecycleGate)
        {
            channel = _channel;
            processingTask = _processingTask;
            _channel = null;
            _processingTask = null;
        }

        if (channel != null)
        {
            channel.Writer.TryComplete();
        }

        if (processingTask != null)
        {
            try
            {
                await processingTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The graceful wait was aborted. The channel is already completed, so the loop processes what remains and ends on its own.
                _log.LogDebug("Observation tick drain wait was cut short by stop cancellation.");
            }
        }
    }

    private async Task ProcessLoopAsync(Channel<ObservationTickEnvelope> channel)
    {
        _log.LogInformation("Observation tick processing loop started");

        try
        {
            await foreach (var envelope in channel.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                // Do not let one failure end the loop (if it ends, no tick of any run is recorded from then on).
                try
                {
                    ProcessEnvelope(envelope);
                }
                catch (Exception ex)
                {
                    ReportItemFailed(envelope.ClientId, processRepository.GetByWebSocketClientId(envelope.ClientId)?.RunId, Describe(envelope), ex);
                }
            }
        }
        catch (Exception ex)
        {
            ReportLoopFailed(channel, ex);
            _log.LogError(ex, "Observation tick processing loop failed");
        }
        finally
        {
            _log.LogInformation("Observation tick processing loop stopped");
        }
    }

    private void ProcessEnvelope(ObservationTickEnvelope envelope)
    {
        if (envelope.Tick != null)
        {
            _processor.Process(envelope.ClientId, envelope.Tick);
        }
        else if (envelope.RunEnd != null)
        {
            _processor.ProcessRunEnd(envelope.ClientId, envelope.RunEnd);
        }
        else if (envelope.Disconnected != null)
        {
            HandleDisconnected(envelope.ClientId, envelope.Disconnected);
        }
    }

    /// <summary>Handling after a disconnection (puts the run end). If it fails, the run is left without how it ended, so the destination run is looked up before the handling (because the handling removes the mapping).</summary>
    private void HandleDisconnected(Guid clientId, Action handleDisconnected)
    {
        var runId = processRepository.GetByWebSocketClientId(clientId)?.RunId;
        try
        {
            handleDisconnected();
        }
        catch (Exception ex)
        {
            ReportItemFailed(clientId, runId, "Handling the disconnection (the run's end may not be recorded)", ex);
        }
    }

    /// <summary>Leaves the mark first and writes the log afterwards (so that a failure of the log does not lose the mark).</summary>
    [Governance.LeavesMark]
    private void ReportItemFailed(Guid clientId, Guid? runId, string what, Exception ex)
    {
        notices.ReportInternalInconsistency(FailureSite, $"{what} for client {clientId} failed: {ex.Message}", runId: runId);
        _log.LogError(ex, "Failed to process an observation queue item: ClientId={ClientId}, RunId={RunId}, Item={Item}", clientId, runId, what);
    }

    /// <summary>
    /// The loop stopped. Puts marks on all registered runs, closes the queue and routes what arrives afterwards to <see cref="ReportNotProcessed"/>,
    /// and does now the handling after disconnections that was left in the queue (the runs of the remaining ticks are already marked as registered runs).
    /// </summary>
    [Governance.LeavesMark]
    private void ReportLoopFailed(Channel<ObservationTickEnvelope> channel, Exception ex)
    {
        _processingStopped = true;
        channel.Writer.TryComplete();

        foreach (var process in processRepository.GetAll())
        {
            ReportTickProcessingStopped(process, ex.Message);
        }

        while (channel.Reader.TryRead(out var left))
        {
            if (left.Disconnected != null)
            {
                HandleDisconnected(left.ClientId, left.Disconnected);
            }
            else if (left.Tick != null)
            {
                ReportNotProcessed(left);
            }
        }
    }

    /// <summary>A tick that arrived after the loop stopped. Becomes a mark on the run of the connection (the dispatcher makes it a Notice if there is no run). The end signal does not carry observations.</summary>
    [Governance.LeavesMark]
    private void ReportNotProcessed(ObservationTickEnvelope envelope)
    {
        if (envelope.Tick == null)
        {
            return;
        }

        unrecordedObservationReporter.ReportForConnection(
            envelope.ClientId,
            TickProcessingStopped,
            TickProcessingStoppedDetail($"tick {envelope.Tick.TickSeq} arrived after the processing loop stopped"));
    }

    [Governance.LeavesMark]
    private void ReportTickProcessingStopped(ObservedProcess process, string detail)
        => unrecordedObservationReporter.Report(process, TickProcessingStopped, TickProcessingStoppedDetail(detail));

    private static readonly UnrecordedObservation TickProcessingStopped =
        new(UnrecordedObservationReason.TickProcessingFailed, BuildId: null, ProjectName: null, FirstTickSeq: null);

    private static string TickProcessingStoppedDetail(string detail)
        => $"The observation tick processing loop stopped; ticks from here on are not recorded: {detail}";

    private static string Describe(ObservationTickEnvelope envelope)
        => envelope.Tick != null ? $"Processing tick {envelope.Tick.TickSeq}"
            : envelope.RunEnd != null ? "Processing the run end notice"
            : "Handling the disconnection";

    /// <summary>Element of the queue. The sending connection, and exactly one of a tick, an end signal, or the handling after a disconnection (processed in arrival order).</summary>
    private readonly record struct ObservationTickEnvelope(
        Guid ClientId,
        ObservationTickMessage? Tick,
        RunEndMessage? RunEnd,
        Action? Disconnected);
}
