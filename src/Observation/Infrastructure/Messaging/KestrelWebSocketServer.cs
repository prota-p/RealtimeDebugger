using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application;
using RealtimeDebugger.Observation.Config;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Infrastructure.Messaging;

/// <summary>Exposes the debugging WebSocket and the Control API endpoints on Kestrel.</summary>
/// <remarks>
/// Has only the receiving end of the transport; delegates message processing after a WebSocket connection to the router, and HTTP commands to the Control API handler.
/// </remarks>
internal sealed class KestrelWebSocketServer(
    WebSocketMessageRouter router,
    DebuggerHostOptions options,
    AccessTokenStore accessToken,
    ILoggerFactory loggerFactory,
    IConnectionPeerProcessQuery? peerProcessQuery = null) : IAsyncDisposable
{
    // Registered by the host only where the OS can be asked. Without it, the process of no peer is known.
    private readonly IConnectionPeerProcessQuery? _peerProcessQuery = peerProcessQuery;
    private readonly ILoggerFactory _loggerFactory = loggerFactory;
    private readonly AccessTokenStore _accessToken = accessToken;
    private readonly WebSocketMessageRouter _router = router;
    private readonly int _port = options.Port;
    private readonly IReadOnlyList<IPAddress> _remoteAddresses = RemoteListenAddresses(options.RemoteDebuggeeListenAddresses);
    private readonly string? _uiUrl = options.UiUrl;
    private IHost? _host;

    /// <summary>The Access Token of this launch, required by the Control API endpoints.</summary>
    public string AccessToken => _accessToken.Value;

    public async Task StartAsync(
        DebuggerRuntimeOrchestrator controlApi,
        CancellationToken token = default)
    {
        if (_host != null) throw new InvalidOperationException("Already started.");

        _host = Host.CreateDefaultBuilder()
            // This server has no output destination. Framework logs also go to the factory passed by the embedding host
            // (coding-standards.md「ログの責務」; leaving the default destinations would print lines to the terminal that bypass the host's level and control character escaping).
            .ConfigureLogging(logging => logging.ClearProviders())
            // In the stop sequence, the orchestrator drains the remaining sessions before stopping the server,
            // so normally graceful shutdown completes immediately. This is a safeguard against regressing to the .NET default 30-second wait.
            .ConfigureServices(services =>
            {
                services.Configure<HostOptions>(o => o.ShutdownTimeout = ObservationTimeouts.ServerShutdown);
                // Startup and shutdown messages (Ctrl+C, environment, content root) belong to the embedding host, and this server does not repeat them.
                services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);
                // Registered as an instance, so disposing this server's host does not dispose the factory (the owner is the embedding host).
                services.AddSingleton(_loggerFactory);
                services.AddRouting();
            })
            .ConfigureWebHostDefaults(web =>
            {
                // The default is loopback only (debuggees and the Control API on the same PC). To accept debuggees on other machines, it also listens
                // on the given addresses, never on all interfaces (that would also reach devices on the same LAN that are outside the closed network).
                web.UseKestrel(o =>
                {
                    o.ListenLocalhost(_port);
                    foreach (var address in _remoteAddresses)
                    {
                        o.Listen(address, _port);
                    }
                });

                web.Configure(app =>
                {
                    var controlApiHandler = new ControlApiEndpointHandler(controlApi, _uiUrl);

                    app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = ObservationTimeouts.WebSocketKeepAliveInterval });
                    app.Use((ctx, next) => ObservationPortAccessPolicy.EnforceAsync(ctx, next, _remoteAddresses.Count > 0, _accessToken.Value));
                    app.UseRouting();
                    app.UseEndpoints(controlApiHandler.Map);
                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Path == "/ws")
                        {
                            if (!ctx.WebSockets.IsWebSocketRequest)
                            {
                                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                                return;
                            }

                            // Ask while the connection is open: the OS forgets the holder of a connection when it closes.
                            var peer = ConnectionPeerResolver.Resolve(ctx, _peerProcessQuery);
                            var socket = await ctx.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
                            await _router.AcceptAsync(socket, peer, ctx.RequestAborted).ConfigureAwait(false);
                            return;
                        }
                        await next(ctx).ConfigureAwait(false);
                    });
                });
            })
            .Build();

        await _host.StartAsync(token).ConfigureAwait(false);
        // Write after listening has started (so that a debugger that failed to start because the port is in use does not break the file of the running debugger).
        _accessToken.WriteFile();
    }

    /// <summary>The addresses to listen on besides loopback: the given ones without duplicates and without the two that <c>ListenLocalhost</c> already covers.</summary>
    /// <exception cref="ArgumentException">An unspecified address (<c>0.0.0.0</c>, <c>::</c>) is given. It would listen on all interfaces.</exception>
    internal static IReadOnlyList<IPAddress> RemoteListenAddresses(IReadOnlyList<IPAddress> addresses)
    {
        if (addresses.FirstOrDefault(a => a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any)) is { } unspecified)
        {
            throw new ArgumentException(
                $"The debuggee endpoint does not listen on the unspecified address {unspecified} (all interfaces). Give the address that the remote debuggee reaches.",
                nameof(addresses));
        }

        return [.. addresses.Where(a => !a.Equals(IPAddress.Loopback) && !a.Equals(IPAddress.IPv6Loopback)).Distinct()];
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is { } h)
        {
            _host = null;
            _accessToken.DeleteFile();

            try
            {
                await h.StopAsync().ConfigureAwait(false);
            }
            finally
            {
                h.Dispose();
            }
        }
    }
}
