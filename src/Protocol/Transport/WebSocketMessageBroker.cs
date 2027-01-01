using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Protocol.Transport;

/// <summary>Manages the send and receive loops for messages over a WebSocket.</summary>
/// <remarks>
/// Brings the queue and handler registration together in one place, and handles both client connections and accepted connections with the same send/receive model.
/// </remarks>
public sealed class WebSocketMessageBroker : IAsyncDisposable
{
    private readonly IWebSocketClient _ws;
    private readonly Channel<IProtocolMessage> _queue;
    private readonly ChannelWriter<IProtocolMessage> _writer;
    private readonly ChannelReader<IProtocolMessage> _reader;
    private readonly WebSocketType _webSocketType;
    private readonly Dictionary<Type, Func<IProtocolMessage, CancellationToken, Task>> _handlers = new Dictionary<Type, Func<IProtocolMessage, CancellationToken, Task>>();
    private Action<string>? _unhandledMessageHandler;
    private readonly CancellationTokenSource _cts = new CancellationTokenSource();
    private readonly IEnvelopeCodec _codec;

    private readonly TaskCompletionSource<bool> _receiveCompletion =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task? _sendLoop;

    // The one message being sent (until SendAsync returns). The sender cannot know whether it was sent, so when stopped it is counted as undelivered.
    private IProtocolMessage? _sending;
    private WebSocketCloseStatus _closeStatus = WebSocketCloseStatus.NormalClosure;
    private Task? _recvLoop;
    private int _started;
    private int _disposed;

    /// <summary>Signals that the receive loop has ended (by disconnection, error, or cancellation). Does not represent the result of the loop (success/exception); shows only the fact that it ended.</summary>
    /// <remarks>The actual exception is handled by `ObserveLoopShutdownAsync` in `StopAsync`, so it is not re-thrown here.</remarks>
    public Task ReceiveCompletion => _receiveCompletion.Task;

    /// <param name="queueCapacity">Capacity of the send queue. The backpressure policy is bounded + Wait (drops nothing; for a peer that does not read, makes the producer wait to convey backpressure). The default 256 is a buffer that absorbs momentary bursts in normal operation (several tick periods) without delaying the detection of a stall.</param>
    public WebSocketMessageBroker(
        IEnvelopeCodec codec,
        IWebSocketClient? acceptedClient = null,
        int queueCapacity = 256)
        : this(
            codec,
            acceptedClient ?? new NetWebSocketClient(),
            acceptedClient is null ? WebSocketType.ClientSideSocket : WebSocketType.ServerSideAcceptedClientSocket,
            queueCapacity)
    {
    }

    /// <summary>Creates a broker for the connecting side with the given connection implementation (an entry point for deterministically testing connections that never return or that fail).</summary>
    internal static WebSocketMessageBroker CreateConnecting(IEnvelopeCodec codec, IWebSocketClient client)
        => new WebSocketMessageBroker(codec, client, WebSocketType.ClientSideSocket, queueCapacity: 256);

    private WebSocketMessageBroker(IEnvelopeCodec codec, IWebSocketClient client, WebSocketType webSocketType, int queueCapacity)
    {
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));

        var opts = new BoundedChannelOptions(queueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            // After stopping, undelivered messages are taken out from another thread (TakeUndelivered), so readers are not limited to one.
            SingleReader = false,
            SingleWriter = false
        };
        _queue = Channel.CreateBounded<IProtocolMessage>(opts);
        _writer = _queue.Writer;
        _reader = _queue.Reader;

        _webSocketType = webSocketType;
        _ws = client;
    }

    /// <summary>Starts the send and receive loops. The client side establishes the connection first.</summary>
    /// <param name="ct">Used only to abort startup (establishing the connection). Stopping loops that have started is the job of <see cref="StopAsync"/>.</param>
    public async Task StartAsync(string? uri = null, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) == 1) throw new ObjectDisposedException(nameof(WebSocketMessageBroker));
        if (Interlocked.Exchange(ref _started, 1) == 1) return;

        if (_webSocketType == WebSocketType.ClientSideSocket)
        {
            if (uri == null)
                throw new ArgumentNullException(nameof(uri), "URI must be provided for client-side WebSocket.");
            await _ws.ConnectAsync(new Uri(uri), ct).ConfigureAwait(false);
        }

        var token = _cts.Token;
        _sendLoop = Task.Run(() => SendLoopAsync(token), token);
        _recvLoop = Task.Run(() => ReceiveLoopAsync(token), token);
        // Self-contained f&f: the continuation only calls TrySetResult and does not throw. The result of the loop itself is observed by StopAsync.
        _ = _recvLoop.ContinueWith(
            static (_, state) => ((TaskCompletionSource<bool>)state!).TrySetResult(true),
            _receiveCompletion,
            TaskScheduler.Default);
    }

    /// <summary>Limit (in bytes) of one received message. When exceeded, the connection is closed (the close reason is <see cref="WebSocketCloseStatus.MessageTooBig"/>).</summary>
    /// <remarks>
    /// Keeps a peer that endlessly sends fragments without an end mark from exhausting memory. The legitimate worst case is a tick at the debuggee's flush limit
    /// (4,096 hits × 5 variables), estimated at about 2.7 MB, so this leaves a margin of about 6 times that. The same value on both sides.
    /// </remarks>
    public const int MaxMessageBytes = 16 * 1024 * 1024;

    /// <summary>Stops the send and receive loops. ct is used only to abort the graceful wait (waiting for the loops to complete); the stop itself always runs to completion.</summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        // Send everything queued before stopping (canceling first would leave pending messages unsent). Whatever could not be sent can be picked up with TakeUndelivered.
        _writer.TryComplete();
        await WaitForSendDrainAsync(ct).ConfigureAwait(false);

        // Do the close handshake before canceling. Canceling a pending receive makes the .NET WebSocket abort the connection (RST),
        // and sent messages that the peer has not read yet (the last tick, the end signal) are discarded on the peer's side.
        try
        {
            using var t = new CancellationTokenSource(TransportTimeouts.CloseHandshake);
            var status = _closeStatus;
            await _ws.CloseAsync(status, status == WebSocketCloseStatus.MessageTooBig ? "Message too big" : "Shutdown", t.Token)
                     .ConfigureAwait(false);
        }
        catch
        {
            // A failure during disconnection must not stop the cleanup in upper layers.
        }

        _cts.Cancel();

        await ObserveLoopShutdownAsync(_sendLoop, TransportTimeouts.GracefulLoopShutdown, ct).ConfigureAwait(false);
        await ObserveLoopShutdownAsync(_recvLoop, TransportTimeouts.GracefulLoopShutdown, ct).ConfigureAwait(false);
    }

    /// <summary>After the stop, takes out the undelivered messages (the one that was being sent + those pending) in send order. Call after <see cref="StopAsync"/>.</summary>
    /// <remarks>
    /// The message that was being sent may have reached the peer (the sender cannot tell what happens after handing it to the OS). The owner decides whether to resend,
    /// and discarding the second copy is the receiver's responsibility (observation ticks are told apart by tick number).
    /// </remarks>
    public IReadOnlyList<IProtocolMessage> TakeUndelivered()
    {
        var undelivered = new List<IProtocolMessage>();
        var sending = Interlocked.Exchange(ref _sending, null);
        if (sending != null)
        {
            undelivered.Add(sending);
        }

        while (_reader.TryRead(out var message))
        {
            undelivered.Add(message);
        }

        return undelivered;
    }

    public async Task EnqueueAsync(IProtocolMessage message, CancellationToken ct = default)
    {
        _codec.EnsureEncodable(message);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, ct);
        await _writer.WriteAsync(message, linked.Token).ConfigureAwait(false);
    }

    /// <summary>The handler receives a CancellationToken with the broker's lifetime. It must be propagated all the way down so that waits inside the handler (such as enqueuing to a queue) can be released when the broker stops.</summary>
    public void RegisterAsyncHandler<T>(Func<T, CancellationToken, Task> handler) where T : class, IProtocolMessage
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        _handlers[typeof(T)] = (msg, ct) => handler((T)msg, ct);
    }

    /// <summary>Called when a message that cannot be decoded (of an unknown form) or a message without a receiver arrives. The connection continues (it is not cut even if the peer is newer than the receiving side).</summary>
    /// <remarks>So that the discard is not silent, the owner leaves a mark in the record. The argument is a short description of what was discarded. Called from the thread of the receive loop.</remarks>
    public void SetUnhandledMessageHandler(Action<string> handler)
        => _unhandledMessageHandler = handler ?? throw new ArgumentNullException(nameof(handler));

    public void RegisterSyncHandler<T>(Action<T> handler) where T : class, IProtocolMessage
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        _handlers[typeof(T)] = (msg, _) =>
        {
            handler((T)msg);
            return Task.CompletedTask;
        };
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        while (await _reader.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            while (_reader.TryRead(out var message))
            {
                Volatile.Write(ref _sending, message);
                await _ws.SendAsync(_codec.Encode(message), ct).ConfigureAwait(false);
                Volatile.Write(ref _sending, null);
            }
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        const int BufferSize = 4 * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        var ms = new MemoryStream();

        try
        {
            while (!ct.IsCancellationRequested && _ws.State == WebSocketState.Open)
            {
                var res = await _ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (res.MessageType == WebSocketMessageType.Close) break;

                if (ms.Length + res.Count > MaxMessageBytes)
                {
                    // When the loop ends, ReceiveCompletion makes the owner call StopAsync, which closes with this reason.
                    _closeStatus = WebSocketCloseStatus.MessageTooBig;
                    break;
                }

                ms.Write(buffer, 0, res.Count);

                if (res.EndOfMessage)
                {
                    await DispatchAsync(ms.ToArray(), ct).ConfigureAwait(false);
                    ms.SetLength(0);
                }
            }
        }
        finally
        {
            ms.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task DispatchAsync(byte[] data, CancellationToken ct)
    {
        var message = _codec.Decode(data);
        if (message == null)
        {
            // Keep the whole connection going even if a payload newer than the receiving side arrives.
            _unhandledMessageHandler?.Invoke($"A message of an unknown kind ({data.Length} bytes)");
            return;
        }

        var type = message.GetType();
        if (_handlers.TryGetValue(type, out var handler))
        {
            await handler(message, ct).ConfigureAwait(false);
        }
        else
        {
            _unhandledMessageHandler?.Invoke($"A {type.Name} that this side does not receive");
        }
    }

    /// <summary>Waits briefly, only while the connection is open, for the send loop to send all pending messages and end on its own.</summary>
    private async Task WaitForSendDrainAsync(CancellationToken ct)
    {
        var sendLoop = _sendLoop;
        if (sendLoop is null || sendLoop.IsCompleted || _ws.State != WebSocketState.Open)
        {
            return;
        }

        using var delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var abandon = Task.Delay(TransportTimeouts.SendDrain, delayCancellation.Token);
        if (await Task.WhenAny(sendLoop, abandon).ConfigureAwait(false) == sendLoop)
        {
            // If the loop wins, release the timer of the Delay. ObserveLoopShutdownAsync looks at the result (exception) of the loop.
            delayCancellation.Cancel();
        }
    }

    private async Task ObserveLoopShutdownAsync(Task? loop, TimeSpan timeout, CancellationToken ct)
    {
        if (loop is null)
        {
            return;
        }

        // netstandard2.0 has no Task.WaitAsync, so wait with WhenAny plus cancellation.
        // The graceful wait can be aborted by either the timeout or the caller's ct (even when aborted, the loop is abandoned and the stop runs to completion).
        using var delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var abandon = Task.Delay(timeout, delayCancellation.Token);
        if (await Task.WhenAny(loop, abandon).ConfigureAwait(false) != loop)
        {
            return;
        }

        // If the loop wins, release the timer of the Delay.
        delayCancellation.Cancel();

        try
        {
            await loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // An end that follows a stop request is treated as normal.
        }
        catch (WebSocketException) when (_cts.IsCancellationRequested || _ws.State != WebSocketState.Open)
        {
            // A receive failure during disconnection, including an incomplete close handshake, is treated as a normal end path.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
        if (_webSocketType == WebSocketType.ClientSideSocket) _ws.Dispose();
    }

    private enum WebSocketType
    {
        ServerSideAcceptedClientSocket,
        ClientSideSocket
    }
}
