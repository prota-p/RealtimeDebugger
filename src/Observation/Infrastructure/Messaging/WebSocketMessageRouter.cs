using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Eventing;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Config;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

/// <remarks>
/// Brings the broker and handler registration of each connection together here, and exposes only connection and disconnection events to upper layers.
/// </remarks>
internal sealed class WebSocketMessageRouter(
    ILogger<WebSocketMessageRouter> logger,
    IEnvelopeCodec codec) : IAsyncDisposable
{
    private readonly ILogger<WebSocketMessageRouter> _log = logger;
    private readonly IEnvelopeCodec _codec = codec;
    private readonly ConcurrentDictionary<Guid, WebSocketMessageBroker> _sessions = new();
    private readonly ConcurrentDictionary<Guid, ConnectionPeer> _peers = new();

    public event Action<Guid>? OnClientConnected;

    public event Action<Guid>? OnClientDisconnected;

    /// <summary>The peer of a connection, as found out when it was accepted. An unknown peer for a connection that is gone.</summary>
    public ConnectionPeer PeerOf(Guid clientId) => _peers.TryGetValue(clientId, out var peer) ? peer : ConnectionPeer.Unknown();

    public async Task AcceptAsync(WebSocket raw, ConnectionPeer peer, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        using var serverClient = new NetServerWebSocketClient(raw);
        var broker = new WebSocketMessageBroker(_codec, serverClient);

        if (!_sessions.TryAdd(id, broker))
        {
            await broker.DisposeAsync().ConfigureAwait(false);
            return;
        }

        _peers[id] = peer;

        try
        {
            // Finish handler registration (the subscribers of OnClientConnected) before starting the receive loop. If later, the first message right after connecting (ProcessRegistrationMessage) could be silently discarded for lack of a handler.
            // In this order, writes to the handler table end before the receive loop starts, and no concurrent access occurs (the same order as WebSocketObservationChannel on the debuggee side).
            // Intentionally not guarded: a subscriber's failure falls to the disconnection in finally as a failure to establish the session. Swallowing it would silently create a session without handlers.
            OnClientConnected?.Invoke(id);

            await broker.StartAsync().ConfigureAwait(false);

            await WaitForDisconnectAsync(broker, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The end of a connection propagates as request cancellation, so it is treated as normal here.
        }
        finally
        {
            _sessions.TryRemove(id, out _);

            // Disconnection cleanup is graceful even if the request's ct has already fired (passing ct would abort it immediately).
            // Before notifying of the disconnection, stop the broker and wait for the receive loop to finish dispatching the messages being received (the last tick, the end signal).
            // If the wait were released first by the request being aborted (the peer closed TCP), the notification would overtake the messages being received.
            await SafeStopAsync(broker, CancellationToken.None).ConfigureAwait(false);

            // Disconnection cleanup continues even on a subscriber exception (the socket close is always executed).
            SafeEventRaiser.Raise(
                _log,
                () => OnClientDisconnected?.Invoke(id),
                "OnClientDisconnected callback failed: ClientId={ClientId}", id);
            _peers.TryRemove(id, out _);

            await SafeCloseAsync(raw).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until the end of the receive loop (disconnection, error) or external cancellation, whichever comes first. Detects disconnection event-driven instead of by polling.</summary>
    private static async Task WaitForDisconnectAsync(WebSocketMessageBroker broker, CancellationToken ct)
    {
        var cancellationTask = Task.Delay(Timeout.Infinite, ct);
        var completed = await Task.WhenAny(broker.ReceiveCompletion, cancellationTask).ConfigureAwait(false);

        if (completed == cancellationTask)
        {
            await cancellationTask.ConfigureAwait(false);
        }
    }

    /// <summary>Has the message accepted into the send queue of the peer's session. false if the peer is absent (an unknown clientId, or a stopped session = a normal case right after disconnection). Cancellation by the caller propagates as OperationCanceledException.</summary>
    public async Task<bool> SendToAsync(Guid clientId, IProtocolMessage message, CancellationToken ct = default)
    {
        if (!_sessions.TryGetValue(clientId, out var broker))
        {
            return false;
        }

        try
        {
            await broker.EnqueueAsync(message, ct).ConfigureAwait(false);
            return true;
        }
#pragma warning disable RTD1801 // A send to a session that is stopping returns "not accepted", and the caller treats it like an absent peer (the configuration remains in the ledger and is resent on reconnection)
        catch (ChannelClosedException)
#pragma warning restore RTD1801
        {
            // A send to a session that has begun stopping. Return "not accepted", the same as for an absent peer.
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Cancellation caused by the broker's internal CTS (session stop). Treated the same as an absent peer.
            return false;
        }
    }

    public void RegisterAsyncHandler<T>(Guid clientId, Func<T, CancellationToken, Task> handler) where T : class, IProtocolMessage
    {
        if (_sessions.TryGetValue(clientId, out var broker))
        {
            broker.RegisterAsyncHandler(handler);
        }
    }

    /// <summary>Called when a message that cannot be decoded or has no receiver is received on that connection (<see cref="WebSocketMessageBroker.SetUnhandledMessageHandler"/>).</summary>
    public void SetUnhandledMessageHandler(Guid clientId, Action<string> handler)
    {
        if (_sessions.TryGetValue(clientId, out var broker))
        {
            broker.SetUnhandledMessageHandler(handler);
        }
    }

    public void RegisterSyncHandler<T>(Guid clientId, Action<T> handler) where T : class, IProtocolMessage
    {
        if (_sessions.TryGetValue(clientId, out var broker))
        {
            broker.RegisterSyncHandler(handler);
        }
    }

    /// <summary>Actively closes and drains the remaining sessions.</summary>
    /// <remarks>
    /// Kestrel's graceful shutdown keeps waiting for WebSocket requests in progress (<see cref="AcceptAsync"/>) to complete,
    /// so call this before stopping the server to end the receive loops. Stopping the broker releases
    /// the wait of <see cref="AcceptAsync"/>, the request completes, and the server can stop immediately.
    /// </remarks>
    public async Task DrainSessionsAsync(CancellationToken ct = default)
    {
        foreach (var broker in _sessions.Values)
        {
            await SafeStopAsync(broker, ct).ConfigureAwait(false);
        }

        _sessions.Clear();
    }

    public async ValueTask DisposeAsync() => await DrainSessionsAsync().ConfigureAwait(false);

    private static async Task SafeStopAsync(WebSocketMessageBroker b, CancellationToken ct)
    {
        try
        {
            // Per-session graceful wait. Can be aborted by either the timeout or the caller's ct.
            using var graceful = CancellationTokenSource.CreateLinkedTokenSource(ct);
            graceful.CancelAfter(ObservationTimeouts.SessionStopGraceful);
            await b.StopAsync(graceful.Token).ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // Cleanup of the stop (a failure during disconnection must not stop the cleanup in upper layers)
        catch
#pragma warning restore RTD1801
        {
            // A failure during disconnection must not stop the cleanup in upper layers.
        }

        try
        {
            await b.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable RTD1801 // Cleanup of the stop (a failure during disconnection must not stop the cleanup in upper layers)
        catch
#pragma warning restore RTD1801
        {
            // A failure during disconnection must not stop the cleanup in upper layers.
        }
    }

    private static async Task SafeCloseAsync(WebSocket raw)
    {
        if (raw.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                await raw.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable RTD1801 // Cleanup of the stop (a failure during disconnection must not stop the cleanup in upper layers)
            catch
#pragma warning restore RTD1801
            {
                // A failure during disconnection must not stop the cleanup in upper layers.
            }
        }

        try
        {
            raw.Dispose();
        }
#pragma warning disable RTD1801 // Cleanup of the stop (a failure during disconnection must not stop the cleanup in upper layers)
        catch
#pragma warning restore RTD1801
        {
            // A failure during disconnection must not stop the cleanup in upper layers.
        }
    }
}
