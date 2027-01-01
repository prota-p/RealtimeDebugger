using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Infrastructure.Messaging;

internal sealed class WebSocketObservationChannel(
    ObservationChannelOptions options,
    IEnvelopeCodec codec,
    InstrumentationLog logger,
    TimeProvider timeProvider,
    Func<IEnvelopeCodec, WebSocketMessageBroker>? brokerFactory = null) : IObservationMessageSender, IAsyncDisposable
{
    private readonly ObservationChannelOptions _options = options;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly InstrumentationLog _log = logger;
    private readonly IEnvelopeCodec _codec = codec;

    // Seam for deterministic tests of remote close (injects a broker with a fake IWebSocketClient). Product code uses the default as is.
    private readonly Func<IEnvelopeCodec, WebSocketMessageBroker> _brokerFactory =
        brokerFactory ?? (static c => new WebSocketMessageBroker(c));

    private readonly List<Action<WebSocketMessageBroker>> _handlerRegistrations = new List<Action<WebSocketMessageBroker>>();

    // Protects: the atomicity of _handlerRegistrations and replaying the registrations to the broker. Does not protect: the lifecycle of _broker (_connectionGate protects it).
    private readonly object _handlerRegistrationGate = new object();

    // Protects: creation and disposal of _broker (serializes connect and disconnect). Does not protect: sending to a connected broker (the broker itself synchronizes).
    private readonly SemaphoreSlim _connectionGate = new SemaphoreSlim(1, 1);

    // volatile because it is read directly from the fast path outside the gate (the start of ConnectAsync / SendAsync).
    private volatile WebSocketMessageBroker? _broker;

    // Protects: _undelivered (the thread handling the disconnect adds, and the dispatch loop drains).
    private readonly object _undeliveredGate = new object();
    private List<IProtocolMessage> _undelivered = new List<IProtocolMessage>();
    private int _disposed;

    /// <summary>Raised when an established connection is disconnected (any of send failure, stop, remote close / receive error). Called synchronously after disposal of the broker completes and before the next reconnect starts, and raised at most once per connection.</summary>
    public event Action? Disconnected;

    /// <summary>Whether it is currently connected (a direct read outside the gate; a guide value that can change immediately after the call).</summary>
    public bool IsConnected => _broker != null;

    /// <summary>Establishes a connection. true only when this call newly established the connection (false if already connected). The caller takes true as the trigger to announce the registrations again.</summary>
    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) == 1)
            throw new ObjectDisposedException(nameof(WebSocketObservationChannel));

        if (_broker != null)
            return false;

        await _connectionGate.WaitAsync(ct).ConfigureAwait(false);
        WebSocketMessageBroker? broker = null;

        try
        {
            if (_broker != null)
                return false;

            broker = _brokerFactory(_codec);
            RegisterHandlers(broker);
            // Commands from the debugger are not observed facts, so only log them (that a configuration is not in effect is visible in the binding report on the debugger side).
            broker.SetUnhandledMessageHandler(description => _log.Warning($"Dropped a message from the debugger: {description}"));
            await StartWithinLimitAsync(broker, ct).ConfigureAwait(false);
            _broker = broker;
            // Self-contained f&f (handles all exceptions internally). Detects remote close / receive errors as a disconnect (the "Debugger disconnect" path of fail-open).
            _ = MonitorReceiveCompletionAsync(broker);
            broker = null;

            _log.Information($"Connected to server: {_options.ServerUrl}");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, $"Failed to connect to server: {_options.ServerUrl}");
            if (broker != null)
            {
                await SafeDisposeBrokerAsync(broker).ConfigureAwait(false);
            }

            throw;
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    /// <summary>Starts the broker (establishes the connection). <see cref="TimeoutException"/> if it does not finish within the limit.</summary>
    /// <remarks>
    /// If a connection attempt does not return, reconnecting by the caller (the dispatch loop) stops there. The limit is counted by racing the attempt against a delay,
    /// and does not rely on cancellation taking effect (even an attempt stuck where it does not listen to cancellation moves on at the limit).
    /// </remarks>
    private async Task StartWithinLimitAsync(WebSocketMessageBroker broker, CancellationToken ct)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var start = broker.StartAsync(_options.ServerUrl, attempt.Token);
        var limit = _timeProvider.Delay(InstrumentationTimeouts.ConnectAttempt, attempt.Token);
        var first = await Task.WhenAny(start, limit).ConfigureAwait(false);

        // Stop the losing side (the timer of the delay if the attempt wins, the attempt if the delay wins).
        attempt.Cancel();

        if (first == start)
        {
            await start.ConfigureAwait(false);
            return;
        }

        // Even if an attempt that was given up fails later, never let it become an unobserved exception.
        _ = start.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        ct.ThrowIfCancellationRequested();
        throw new TimeoutException(
            $"Connecting to the debugger did not finish within {InstrumentationTimeouts.ConnectAttempt.TotalSeconds:0} seconds.");
    }

    public async Task SendAsync(IProtocolMessage message, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) == 1)
            throw new ObjectDisposedException(nameof(WebSocketObservationChannel));

        if (message == null)
            throw new ArgumentNullException(nameof(message));

        var broker = _broker ?? throw new InvalidOperationException("Observation channel is not connected.");
        await broker.EnqueueAsync(message, ct).ConfigureAwait(false);
        _log.Debug($"Sent message: {message.GetType().Name}");
    }

    /// <summary>Drains the messages left undelivered at the disconnect, in sending order. The dispatch loop puts them back at the head of the send queue on the next connection.</summary>
    public IReadOnlyList<IProtocolMessage> TakeUndelivered()
    {
        lock (_undeliveredGate)
        {
            var undelivered = _undelivered;
            _undelivered = new List<IProtocolMessage>();
            return undelivered;
        }
    }

    public void RegisterAsyncHandler<T>(Func<T, CancellationToken, Task> handler) where T : class, IProtocolMessage
    {
        if (Volatile.Read(ref _disposed) == 1)
            throw new ObjectDisposedException(nameof(WebSocketObservationChannel));

        if (handler == null)
            throw new ArgumentNullException(nameof(handler));

        lock (_handlerRegistrationGate)
        {
            _handlerRegistrations.Add(broker => broker.RegisterAsyncHandler(handler));
            _broker?.RegisterAsyncHandler(handler);
        }
    }

    public async Task DisconnectAsync()
    {
        if (_broker == null)
            return;

        WebSocketMessageBroker? brokerToDispose = null;
        await _connectionGate.WaitAsync().ConfigureAwait(false);

        try
        {
            brokerToDispose = _broker;
            _broker = null;
        }
        finally
        {
            _connectionGate.Release();
        }

        if (brokerToDispose != null)
        {
            await SafeDisposeBrokerAsync(brokerToDispose).ConfigureAwait(false);
            KeepUndelivered(brokerToDispose);
            RaiseDisconnected();
        }
    }

    private void RaiseDisconnected()
    {
        try
        {
            Disconnected?.Invoke();
        }
#pragma warning disable RTD1801 // Isolation of subscriber failures. Never stop the processing after a disconnect (reconnecting)
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            // Never stop the disconnect processing (and the reconnect that follows) because of a failure on the subscriber side.
            _log.Warning(ex, "Disconnected callback failed");
        }
    }

    /// <summary>Treats the end of the receive loop (remote close / receive error) as a disconnect, disposes the broker, and raises Disconnected.</summary>
    /// <remarks>Races with an explicit <see cref="DisconnectAsync"/> for ownership of the broker, which can be claimed only once under _connectionGate, so only one of the two raises Disconnected (exactly-once).</remarks>
    private async Task MonitorReceiveCompletionAsync(WebSocketMessageBroker broker)
    {
        // ReceiveCompletion completes only by TrySetResult (never faults).
        await broker.ReceiveCompletion.ConfigureAwait(false);

        bool claimed;
        try
        {
            claimed = await TryClaimBrokerAsync(broker).ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // Cleanup on stop (already through DisposeAsync; DisconnectAsync has finished the disconnect processing)
        catch (ObjectDisposedException)
#pragma warning restore RTD1801
        {
            // Already through DisposeAsync. The disconnect processing has completed on the DisconnectAsync side.
            return;
        }

        if (!claimed)
        {
            // An explicit disconnect or a reconnect has already handled it first.
            return;
        }

        _log.Warning($"Connection to server lost: {_options.ServerUrl}");
        await SafeDisposeBrokerAsync(broker).ConfigureAwait(false);
        KeepUndelivered(broker);
        RaiseDisconnected();
    }

    /// <summary>Claims the right to process the disconnect only if the given broker is the current connection (sets _broker to null).</summary>
    private async Task<bool> TryClaimBrokerAsync(WebSocketMessageBroker broker)
    {
        await _connectionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(_broker, broker))
            {
                return false;
            }

            _broker = null;
            return true;
        }
        finally
        {
            _connectionGate.Release();
        }
    }

    /// <summary>Keeps what the stopped broker left undelivered (call after disposing the broker).</summary>
    private void KeepUndelivered(WebSocketMessageBroker broker)
    {
        var undelivered = broker.TakeUndelivered();
        if (undelivered.Count == 0)
        {
            return;
        }

        lock (_undeliveredGate)
        {
            _undelivered.AddRange(undelivered);
        }

        _log.Information($"Kept undelivered messages to resend after reconnect: {undelivered.Count}");
    }

    private void RegisterHandlers(WebSocketMessageBroker broker)
    {
        lock (_handlerRegistrationGate)
        {
            foreach (var registerHandler in _handlerRegistrations)
            {
                registerHandler(broker);
            }
        }
    }

    private async Task SafeDisposeBrokerAsync(WebSocketMessageBroker broker)
    {
        try
        {
            await broker.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // Cleanup on stop (carries no observed facts)
        catch (Exception ex)
#pragma warning restore RTD1801
        {
            _log.Warning(ex, "Error disposing broker");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        await DisconnectAsync().ConfigureAwait(false);
        _connectionGate.Dispose();
    }
}
