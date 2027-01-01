using RealtimeDebugger.Protocol.Transport;
using System.Net.WebSockets;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

internal sealed class NetServerWebSocketClient(WebSocket ws) : IWebSocketClient, IDisposable
{
    public WebSocketState State => ws.State;
    public Task ConnectAsync(Uri uri, CancellationToken token) => Task.CompletedTask; // no-op
    public Task CloseAsync(WebSocketCloseStatus status, string desc, CancellationToken token)
        => ws.CloseAsync(status, desc, token);

    public async Task SendAsync(byte[] data, CancellationToken token)
        => await ws.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Binary, true, token).ConfigureAwait(false);

    public Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
        => ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);

    public void Dispose() => ws.Dispose();
}
