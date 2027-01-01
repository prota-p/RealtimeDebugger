using System;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace RealtimeDebugger.Protocol.Transport;

/// <summary>Replacement point for the implementation of WebSocket communication.</summary>
/// <remarks>
/// Separates differences between runtime environments from the broker and makes only the connection API common.
/// </remarks>
public interface IWebSocketClient
{
    Task ConnectAsync(Uri uri, CancellationToken token);
    Task SendAsync(byte[] data, CancellationToken token);
    Task<WebSocketReceiveResult> ReceiveAsync(byte[] buffer, CancellationToken token);
    Task CloseAsync(WebSocketCloseStatus status, string desc, CancellationToken token);
    WebSocketState State { get; }
    void Dispose();
}
