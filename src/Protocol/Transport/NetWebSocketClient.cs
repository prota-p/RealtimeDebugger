using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Protocol.Transport;

/// <summary>Default implementation of <see cref="IWebSocketClient"/> with the .NET <see cref="ClientWebSocket"/> (used for connections from the debuggee).</summary>
internal class NetWebSocketClient : IWebSocketClient, IDisposable
{
    private readonly ClientWebSocket _ws = new ClientWebSocket();

    public WebSocketState State => _ws.State;

    public async Task ConnectAsync(Uri uri, CancellationToken token)
    {
        await _ws.ConnectAsync(uri, token).ConfigureAwait(false);
    }

    public async Task SendAsync(byte[] data, CancellationToken token)
    {
        var buffer = new ArraySegment<byte>(data);
        await _ws.SendAsync(buffer, WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
    }

    public async Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token)
    {
        var seg = new ArraySegment<byte>(buffer);
        return await _ws.ReceiveAsync(seg, token).ConfigureAwait(false);
    }

    public async Task CloseAsync(WebSocketCloseStatus status, string desc, CancellationToken token)
    {
        await _ws.CloseAsync(status, desc, token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _ws.Dispose();
    }
}
