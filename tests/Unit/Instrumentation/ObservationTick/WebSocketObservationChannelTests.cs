using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.Control;
using RealtimeDebugger.Instrumentation.Config;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using RealtimeDebugger.Tests.Unit.Support;
using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>
/// Detection of disconnection by a remote close / receive error (the "Debugger disconnected" path of fail-open).
/// Pins down that Disconnected is raised exactly once, and that the state returns to one that can reconnect after the disconnection.
/// </summary>
public sealed class WebSocketObservationChannelTests
{
    [Fact]
    public async Task RemoteClose_ShouldRaiseDisconnectedExactlyOnce_AndAllowReconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new RemoteControlledWebSocketClient();
        var second = new RemoteControlledWebSocketClient();
        await using var channel = CreateChannel(first, second);

        var disconnectedCount = 0;
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Disconnected += () =>
        {
            Interlocked.Increment(ref disconnectedCount);
            disconnected.TrySetResult();
        };

        await channel.ConnectAsync(ct);
        first.SimulateRemoteClose();

        await disconnected.Task.WaitAsync(ct);
        Assert.Equal(1, Volatile.Read(ref disconnectedCount));

        // The dead broker has been detached, and an explicit reconnection is accepted (it does not reconnect automatically)
        await channel.ConnectAsync(ct);
        await channel.DisconnectAsync();
        Assert.Equal(2, Volatile.Read(ref disconnectedCount));
    }

    [Fact]
    public async Task DisconnectAsync_AfterRemoteCloseHandled_ShouldNotRaiseDisconnectedAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new RemoteControlledWebSocketClient();
        await using var channel = CreateChannel(client);

        var disconnectedCount = 0;
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Disconnected += () =>
        {
            Interlocked.Increment(ref disconnectedCount);
            disconnected.TrySetResult();
        };

        await channel.ConnectAsync(ct);
        client.SimulateRemoteClose();
        await disconnected.Task.WaitAsync(ct);

        // The remote close side has already handled the disconnection, so the explicit disconnection is a no-op (exactly once)
        await channel.DisconnectAsync();
        Assert.Equal(1, Volatile.Read(ref disconnectedCount));
    }

    [Fact]
    public async Task ConnectAsync_ShouldReportNewConnection_OnlyWhenEstablishing()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = new RemoteControlledWebSocketClient();
        var second = new RemoteControlledWebSocketClient();
        await using var channel = CreateChannel(first, second);

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Disconnected += () => disconnected.TrySetResult();

        // true is the signal that "this call newly established it", and triggers the caller (the dispatch loop) to announce its registration again
        Assert.True(await channel.ConnectAsync(ct));
        Assert.True(channel.IsConnected);
        Assert.False(await channel.ConnectAsync(ct));

        first.SimulateRemoteClose();
        await disconnected.Task.WaitAsync(ct);

        Assert.True(await channel.ConnectAsync(ct));
    }

    [Fact]
    [Trait("Spec", "Spec.WaitPoint.FailOpen")]
    public async Task RemoteClose_ShouldReleaseInfiniteWaiters_ViaDisconnectedEvent()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new RemoteControlledWebSocketClient();
        await using var channel = CreateChannel(client);

        var eventBuffer = new TraceEventBuffer();
        var events = new WaitEventCollector(eventBuffer);
        using var controller = DebuggeeRuntimeGraphFactory.CreateGateController(eventBuffer);
        // In production, DebuggeeRuntimeOrchestrator.Initialize does the same wiring
        // (Disconnected → release is verified on the orchestrator side by WaitPointGateControllerTests.ChannelDisconnect_*)
        channel.Disconnected += controller.ReleaseAll;

        var projectState = ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object)));
        controller.ApplySnapshot(projectState, [new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        var waiter = BlockingWaiter.Start(() => controller.Wait(projectState, 3), ct);

        await channel.ConnectAsync(ct);

        // Confirm that waiting began by the start of the wait ("not completed yet" alone cannot be told apart from a release before waiting)
        events.WaitForStart();

        client.SimulateRemoteClose();

        await waiter.WaitAsync(UnitTimeouts.Hang, ct);
    }

    [Fact]
    public async Task RemoteClose_ShouldKeepUndeliveredMessages_ForResendAfterReconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = new RemoteControlledWebSocketClient(blockSends: true);
        await using var channel = CreateChannel(client);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        channel.Disconnected += () => disconnected.TrySetResult();

        await channel.ConnectAsync(ct);
        await channel.SendAsync(new ObservationTickMessage { TickSeq = 1 }, ct);
        await client.SendStarted.Task.WaitAsync(ct);
        await channel.SendAsync(new ObservationTickMessage { TickSeq = 2 }, ct);
        client.SimulateRemoteClose();
        await disconnected.Task.WaitAsync(ct);

        // The one message being sent (unknown whether it arrived) and the send queue are handed to the next connection, still in sending order.
        var undelivered = channel.TakeUndelivered();
        Assert.Equal([1UL, 2UL], undelivered.Cast<ObservationTickMessage>().Select(message => message.TickSeq));
        Assert.Empty(channel.TakeUndelivered());
    }

    [Fact]
    public async Task ConnectAsync_ShouldFailAtTheLimit_AndLetTheNextAttemptConnect_WhenAnAttemptNeverReturns()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new ManualTimeProvider();
        await using var channel = CreateConnectingChannel(time, new NeverConnectingWebSocketClient(), new ConnectingWebSocketClient());

        var stuckAttempt = channel.ConnectAsync(ct);
        await time.WaitForTimerAsync(1, ct).WaitAsync(UnitTimeouts.Hang, ct);
        Assert.False(stuckAttempt.IsCompleted);

        time.Advance(InstrumentationTimeouts.ConnectAttempt);

        // An attempt that never returns fails at the limit and does not stop reconnecting (the next attempt establishes a new connection).
        await Assert.ThrowsAsync<TimeoutException>(() => stuckAttempt.WaitAsync(UnitTimeouts.Hang, ct));
        Assert.False(channel.IsConnected);
        Assert.True(await channel.ConnectAsync(ct).WaitAsync(UnitTimeouts.Hang, ct));
    }

    [Fact]
    public async Task ConnectAsync_ShouldBeCanceled_NotTimedOut_WhenTheCallerCancelsAStuckAttempt()
    {
        var ct = TestContext.Current.CancellationToken;
        var time = new ManualTimeProvider();
        await using var channel = CreateConnectingChannel(time, new NeverConnectingWebSocketClient());
        using var callerCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var stuckAttempt = channel.ConnectAsync(callerCancellation.Token);
        await time.WaitForTimerAsync(1, ct).WaitAsync(UnitTimeouts.Hang, ct);
        callerCancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stuckAttempt.WaitAsync(UnitTimeouts.Hang, ct));
    }

    private static WebSocketObservationChannel CreateChannel(params RemoteControlledWebSocketClient[] clients)
    {
        var pendingClients = new ConcurrentQueue<RemoteControlledWebSocketClient>(clients);
        return new WebSocketObservationChannel(
            // A dummy URL that does not point at a real port, because the broker is a fake.
            new ObservationChannelOptions { ServerUrl = "ws://localhost:0/ws" },
            new ProtobufEnvelopeCodec(),
            InstrumentationLog.Disabled,
            TimeProvider.System,
            codec => pendingClients.TryDequeue(out var client)
                ? new WebSocketMessageBroker(codec, client)
                : throw new InvalidOperationException("No scripted client available."));
    }

    /// <summary>A channel that creates brokers going through the connect procedure, in the order of the given connections.</summary>
    private static WebSocketObservationChannel CreateConnectingChannel(TimeProvider timeProvider, params IWebSocketClient[] clients)
    {
        var pendingClients = new ConcurrentQueue<IWebSocketClient>(clients);
        return new WebSocketObservationChannel(
            new ObservationChannelOptions { ServerUrl = "ws://localhost:0/ws" },
            new ProtobufEnvelopeCodec(),
            InstrumentationLog.Disabled,
            timeProvider,
            codec => pendingClients.TryDequeue(out var client)
                ? WebSocketMessageBroker.CreateConnecting(codec, client)
                : throw new InvalidOperationException("No scripted client available."));
    }

    /// <summary>A fake connection whose connect never returns and does not listen to cancellation either (the shape of connecting to a peer that does not respond).</summary>
    private sealed class NeverConnectingWebSocketClient : IWebSocketClient
    {
        private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WebSocketState State => WebSocketState.Connecting;

        public Task ConnectAsync(Uri uri, CancellationToken token) => _never.Task;

        public Task SendAsync(byte[] data, CancellationToken token) => Task.CompletedTask;

        public Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
            => throw new InvalidOperationException("A client that never connected must not receive.");

        public Task CloseAsync(WebSocketCloseStatus status, string desc, CancellationToken token) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    /// <summary>A fake connection that connects immediately and whose receive waits until it is stopped.</summary>
    private sealed class ConnectingWebSocketClient : IWebSocketClient
    {
        public WebSocketState State { get; private set; } = WebSocketState.Connecting;

        public Task ConnectAsync(Uri uri, CancellationToken token)
        {
            State = WebSocketState.Open;
            return Task.CompletedTask;
        }

        public Task SendAsync(byte[] data, CancellationToken token) => Task.CompletedTask;

        public async Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("Unreachable.");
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

    /// <summary>A fake server-side connection that keeps receive pending and, when told to, returns a Close frame to imitate a remote close.</summary>
    private sealed class RemoteControlledWebSocketClient(bool blockSends = false) : IWebSocketClient
    {
        private readonly TaskCompletionSource _closeRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public WebSocketState State { get; private set; } = WebSocketState.Open;

        /// <summary>Sending has started (with blockSends, it does not return until the peer disconnects).</summary>
        public TaskCompletionSource SendStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void SimulateRemoteClose()
        {
            State = WebSocketState.CloseReceived;
            _closeRequested.TrySetResult();
        }

        public Task ConnectAsync(Uri uri, CancellationToken token)
            => throw new InvalidOperationException("Accepted client must not connect.");

        public async Task SendAsync(byte[] data, CancellationToken token)
        {
            SendStarted.TrySetResult();
            if (blockSends)
            {
                await Task.Delay(Timeout.Infinite, token);
            }
        }

        public async Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
        {
            await _closeRequested.Task.WaitAsync(token);
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, endOfMessage: true);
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
