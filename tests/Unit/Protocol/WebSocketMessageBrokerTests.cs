using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace RealtimeDebugger.Tests.Unit.Protocol;

public sealed class WebSocketMessageBrokerTests
{
    [Fact]
    public async Task StopAsync_ShouldCancelHandlerToken_AndReleaseBlockedReceiveLoop()
    {
        var ct = TestContext.Current.CancellationToken;
        var codec = new ProtobufEnvelopeCodec();
        var client = new ScriptedWebSocketClient([codec.Encode(new ObservationTickMessage { TickSeq = 1 })]);
        var broker = new WebSocketMessageBroker(codec, client);
        var handlerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handlerCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        broker.RegisterAsyncHandler<ObservationTickMessage>(async (_, handlerCt) =>
        {
            handlerEntered.TrySetResult();
            try
            {
                // Imitates an indefinite wait inside a handler, such as waiting on queue backpressure.
                await Task.Delay(Timeout.Infinite, handlerCt);
            }
            catch (OperationCanceledException)
            {
                handlerCancelled.TrySetResult();
                throw;
            }
        });

        await broker.StartAsync(uri: null, ct);
        await handlerEntered.Task.WaitAsync(ct);

        await broker.StopAsync(ct);

        await handlerCancelled.Task.WaitAsync(ct);
        await broker.ReceiveCompletion.WaitAsync(ct);
        await broker.DisposeAsync();
    }

    [Fact]
    public async Task StartAsync_ShouldPropagateCancellation_ToConnect()
    {
        var broker = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // If ct did not reach ConnectAsync, it would be a real connection failure (WebSocketException), so an OCE is the proof of propagation.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => broker.StartAsync("ws://localhost:1/ws", cts.Token));

        await broker.DisposeAsync();
    }

    [Fact]
    public async Task TakeUndelivered_ShouldReturnFailedMessageAndQueuedOnes_InSendOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new SendingWebSocketClient(failSends: true);
        var broker = new WebSocketMessageBroker(new ProtobufEnvelopeCodec(), client);
        await broker.StartAsync(uri: null, ct);

        await broker.EnqueueAsync(new ObservationTickMessage { TickSeq = 1 }, ct);
        await client.SendAttempted.Task.WaitAsync(ct);
        await broker.EnqueueAsync(new ObservationTickMessage { TickSeq = 2 }, ct);
        await broker.EnqueueAsync(new ObservationTickMessage { TickSeq = 3 }, ct);
        await broker.StopAsync(ct);

        // The one message that failed while being sent (the sender does not know whether it arrived) is also counted as undelivered.
        var undelivered = broker.TakeUndelivered();
        Assert.Equal([1UL, 2UL, 3UL], undelivered.Cast<ObservationTickMessage>().Select(message => message.TickSeq));
        Assert.Empty(broker.TakeUndelivered());
        await broker.DisposeAsync();
    }

    [Fact]
    public async Task StopAsync_ShouldSendQueuedMessages_BeforeClosing()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new SendingWebSocketClient(failSends: false);
        var broker = new WebSocketMessageBroker(new ProtobufEnvelopeCodec(), client);
        await broker.StartAsync(uri: null, ct);

        for (ulong tickSeq = 1; tickSeq <= 3; tickSeq++)
        {
            await broker.EnqueueAsync(new ObservationTickMessage { TickSeq = tickSeq }, ct);
        }

        // The stop begins while sending the first message is blocked. The stop does not finish until all queued messages are sent
        await client.SendAttempted.Task.WaitAsync(ct);
        var stop = broker.StopAsync(ct);
        Assert.False(stop.IsCompleted, "StopAsync must wait for the queued messages to be sent.");
        client.ReleaseSends();
        await stop;

        // The last tick and the end notice at exit are all sent before stopping (canceling first would leave queued messages).
        Assert.Equal(3, client.SentCount);
        Assert.Empty(broker.TakeUndelivered());
        await broker.DisposeAsync();
    }

    [Fact]
    public async Task UnhandledMessage_ShouldBeReported_WhenNoHandlerIsRegistered()
    {
        var ct = TestContext.Current.CancellationToken;
        var codec = new ProtobufEnvelopeCodec();
        var client = new ScriptedWebSocketClient([codec.Encode(new RunEndMessage { LastTickSeq = 5 })]);
        var broker = new WebSocketMessageBroker(codec, client);
        var reported = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        broker.SetUnhandledMessageHandler(description => reported.TrySetResult(description));

        await broker.StartAsync(uri: null, ct);

        // It is not silently discarded; the owner is told what was discarded (the connection continues).
        Assert.Contains(nameof(RunEndMessage), await reported.Task.WaitAsync(ct));
        await broker.DisposeAsync();
    }

    /// <summary>A connection fake that counts sends (or makes them fail every time). Receiving waits until the token is canceled.</summary>
    private sealed class SendingWebSocketClient(bool failSends) : IWebSocketClient
    {
        // A send does not finish until the test opens it (creates, without relying on time, a peer that leaves queued messages unless waited for before stopping)
        private readonly TaskCompletionSource _sendsReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _sentCount;

        public TaskCompletionSource SendAttempted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseSends() => _sendsReleased.TrySetResult();

        public int SentCount => Volatile.Read(ref _sentCount);

        public WebSocketState State { get; private set; } = WebSocketState.Open;

        public Task ConnectAsync(Uri uri, CancellationToken token)
            => throw new InvalidOperationException("Accepted client must not connect.");

        public async Task SendAsync(byte[] data, CancellationToken token)
        {
            SendAttempted.TrySetResult();
            if (failSends)
            {
                throw new WebSocketException("The connection was lost while sending.");
            }

            await _sendsReleased.Task.WaitAsync(token);
            Interlocked.Increment(ref _sentCount);
        }

        public async Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("unreachable");
        }

        public Task CloseAsync(WebSocketCloseStatus status, string desc, CancellationToken token)
        {
            State = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>A server-side connection fake that delivers the registered payloads one by one, and when they run out, waits until the token is canceled.</summary>
    private sealed class ScriptedWebSocketClient(IEnumerable<byte[]> payloads) : IWebSocketClient
    {
        private readonly ConcurrentQueue<byte[]> _payloads = new(payloads);

        public WebSocketState State { get; private set; } = WebSocketState.Open;

        public Task ConnectAsync(Uri uri, CancellationToken token)
            => throw new InvalidOperationException("Accepted client must not connect.");

        public Task SendAsync(byte[] data, CancellationToken token) => Task.CompletedTask;

        public async Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
        {
            if (_payloads.TryDequeue(out var payload))
            {
                payload.CopyTo(buffer, 0);
                return new WebSocketReceiveResult(payload.Length, WebSocketMessageType.Binary, endOfMessage: true);
            }

            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("unreachable");
        }

        public Task CloseAsync(WebSocketCloseStatus status, string desc, CancellationToken token)
        {
            State = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }
}
