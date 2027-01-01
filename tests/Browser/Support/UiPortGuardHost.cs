using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser.Support;

/// <summary>
/// The real host assembly (<see cref="DebuggerApp"/>) started without a browser, for the tests of the guards of the UI endpoint.
/// Started per test on dedicated ports, so the test classes that use it are in <see cref="Collection"/> (serial).
/// </summary>
internal sealed class UiPortGuardHost : IAsyncDisposable
{
    public const string Collection = "UiPortGuard";
    public const int UiPort = TestPorts.UiPortGuardUi;

    private readonly DebuggerApp _app;
    private readonly ConcurrentQueue<string> _lines;
    private readonly ConcurrentQueue<string> _accessLines;
    private HttpClient? _http;

    private UiPortGuardHost(DebuggerApp app, ConcurrentQueue<string> lines, ConcurrentQueue<string> accessLines, string rootPath)
    {
        _app = app;
        _lines = lines;
        _accessLines = accessLines;
        RootPath = rootPath;
    }

    public string RootPath { get; }

    /// <summary>The Access Token of this launch (the value read from the file).</summary>
    public string AccessToken { get; private set; } = string.Empty;

    /// <summary>Sends with the cookie the browser has after <c>?token=</c>. Does not follow redirects.</summary>
    public HttpClient Http => _http ??= CreateClient($"rtd-token-{UiPort}={AccessToken}");

    /// <summary>A peer without the cookie (does not follow redirects, and does not remember received cookies).</summary>
    public HttpClient Anonymous { get; } = CreateClient(cookie: null);

    /// <summary>The lines client-log wrote (log name <c>RealtimeDebugger.Browser</c>).</summary>
    public string[] BrowserLines => [.. _lines];

    /// <summary>The lines the access check of the UI endpoint wrote (a rejected Origin whose name is an allowed one).</summary>
    public string[] AccessLines => [.. _accessLines];

    /// <param name="allowedOrigins">Values of <c>--allowed-origin</c>, as the startup options hold them (separated by `;`).</param>
    public static async Task<UiPortGuardHost> StartAsync(string allowedOrigins = "")
    {
        // Place `.rtd` in a temporary directory (if not specified, it is searched for upward from the current directory and the location of the exe, and the repository's `.rtd` would be used).
        var rootPath = Path.Combine(Path.GetTempPath(), "rtd-ui-port-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(rootPath, ".rtd"));
        var lines = new ConcurrentQueue<string>();
        var accessLines = new ConcurrentQueue<string>();
        var app = DebuggerApp.Create(
            new DebuggerAppOptions(Port: TestPorts.UiPortGuardObservation, UiPort: UiPort, NoBrowser: true, AllowedOrigins: allowedOrigins, RootPath: rootPath),
            configureLogging: logging => logging.AddProvider(new LineProvider(lines, accessLines)));
        var host = new UiPortGuardHost(app, lines, accessLines, rootPath);
        try
        {
            await app.StartAsync(TestContext.Current.CancellationToken);
            host.AccessToken = (await AccessTokenFile.WaitAsync(TestPorts.UiPortGuardObservation, TestContext.Current.CancellationToken)).Token;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        return host;
    }

    /// <summary>The response is a rejection, and names the check that rejected it.</summary>
    public static void AssertRejected(HttpResponseMessage response, HttpStatusCode status, string reason)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(reason, string.Join(",", response.Headers.GetValues(LocalOrigin.RejectedHeader)));
    }

    /// <summary>The request with which a page starts a circuit (a browser always adds Origin to a POST).</summary>
    public static HttpRequestMessage Negotiate(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/_blazor/negotiate?negotiateVersion=1");
        request.Headers.Add("Origin", origin);
        return request;
    }

    /// <summary>The request with which a page writes a line to client-log.</summary>
    public static HttpRequestMessage ClientLog(string? origin, string contentType, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/_rtd/client-log")
        {
            Content = new StringContent(body, Encoding.UTF8, contentType),
        };
        if (origin != null)
        {
            request.Headers.Add("Origin", origin);
        }

        return request;
    }

    public async ValueTask DisposeAsync()
    {
        _http?.Dispose();
        Anonymous.Dispose();
        await _app.StopAsync();
        Directory.Delete(RootPath, recursive: true);
    }

    private static HttpClient CreateClient(string? cookie)
    {
        var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://localhost:{UiPort}"),
        };
        if (cookie != null)
        {
            http.DefaultRequestHeaders.Add("Cookie", cookie);
        }

        return http;
    }

    /// <summary>Collects only the lines of client-log and of the access check of the UI endpoint. Other logs are discarded.</summary>
    private sealed class LineProvider(ConcurrentQueue<string> browserLines, ConcurrentQueue<string> accessLines) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName switch
        {
            "RealtimeDebugger.Browser" => browserLines,
            "RealtimeDebugger.Hosts.App.Services.UiPortAccessPolicy" => accessLines,
            _ => null,
        });

        public void Dispose()
        {
        }

        private sealed class Logger(ConcurrentQueue<string>? lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => lines != null;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => lines?.Enqueue(formatter(state, exception));
        }
    }
}
