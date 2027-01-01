using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Browser;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;
using Serilog;

namespace RealtimeDebugger.Tests.Browser.Support;

/// <summary>
/// The collection fixture of the browser layer: has 1 headless browser per collection, and for each test starts a real host (<see cref="DebuggerApp"/>)
/// in the test process and opens 1 tab (<see cref="StartAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// The host is restarted for each test so that observation state is not carried over between tests. The host keeps ended runs in the Explorer,
/// and configurations and Recordings also pile up in `.rtd`, so if 1 host were reused, the Explorer rows of later tests would be pushed out of the virtualized range,
/// and the lists of configurations and Recordings would start with the remains of earlier tests. Host startup is under 1 second in process, so only the browser (seconds to start) is shared.
/// </para>
/// <para>
/// Ports are per collection (<see cref="DebuggeeIntegrationCollections"/>), so the collections run in parallel with each other.
/// The storage location of `.rtd` (<c>--root</c>) is a temporary directory per test, and is removed at the end of the test.
/// If no browser is found, nothing is started, and each test skips with <see cref="RequireBrowser"/> at its beginning.
/// The host's logs go to the diagnostics buffer of the collection (output only for a failed test; README of Harness).
/// </para>
/// </remarks>
public abstract class BrowserDebuggerHost : IAsyncLifetime
{
    private readonly string _collectionName;
    private string? _browserExecutable;
    private HeadlessBrowser? _browser;

    private protected BrowserDebuggerHost(string collectionName)
    {
        _collectionName = collectionName;
        ObservationPort = DebuggeeIntegrationCollections.PortOf(collectionName);
        (UiPort, CdpPort) = DebuggeeIntegrationCollections.BrowserPortsOf(collectionName);
    }

    /// <summary>The Observation port (where the debuggee connects, and the Control API).</summary>
    public int ObservationPort { get; }

    public int UiPort { get; }

    public int CdpPort { get; }

    public string UiUrl => $"http://localhost:{UiPort}/";

    public async ValueTask InitializeAsync()
    {
        _browserExecutable = BrowserLaunch.FindExecutable();
        if (_browserExecutable is null)
        {
            return;
        }

        _browser = await HeadlessBrowser.StartAsync(_browserExecutable, CdpPort, TestContext.Current.CancellationToken);
    }

    /// <summary>Skips the test if there is no browser. Called at the beginning of each test.</summary>
    public void RequireBrowser()
    {
        if (_browserExecutable is null)
        {
            Assert.Skip(
                $"No browser for the browser tests (set {BrowserLaunch.BrowserPathEnvironmentVariableName} or install Chrome).");
        }
    }

    /// <summary>Starts the host and opens the UI in a new tab. Disposing closes the tab, stops the host and deletes the root.</summary>
    /// <param name="query">The query to add to the UI's URL (without <c>?</c>).</param>
    /// <param name="configure">Replacement of the host's registrations only for this test (called after the default registrations and <see cref="PrepareSession"/>).</param>
    internal async Task<BrowserSession> StartAsync(string? query = null, Action<IServiceCollection>? configure = null)
    {
        var browser = _browser ?? throw new InvalidOperationException("The browser is not running. Call RequireBrowser() first.");
        var ct = TestContext.Current.CancellationToken;

        var rootPath = Path.Combine(Path.GetTempPath(), "rtd-browser-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(rootPath, ".rtd"));
        var prepared = PrepareSession(rootPath);
        Action<IServiceCollection>? configureServices = prepared is null && configure is null ? null : services =>
        {
            prepared?.Invoke(services);
            configure?.Invoke(services);
        };

        var serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            // Like the host's defaults, do not let logs of each render and each request bury our own logs.
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.Sink(new IntegrationDiagnosticsSink(IntegrationDiagnostics.BufferOf(_collectionName)))
            .CreateLogger();

        var app = DebuggerApp.Create(
            new DebuggerAppOptions(Port: ObservationPort, UiPort: UiPort, NoBrowser: true, RootPath: rootPath),
            configureServices,
            logging => logging.AddSerilog(serilogLogger, dispose: true));

        var session = new BrowserSession(app, rootPath, ObservationPort);
        try
        {
            await app.StartAsync(ct);
            // As when the debugger opens the default browser, pass the Access Token with ?token= (the UI endpoint moves it to a cookie and redirects to the URL without the value).
            session.AccessToken = (await AccessTokenFile.WaitAsync(ObservationPort, ct)).Token;
            var url = string.IsNullOrEmpty(query) ? UiUrl : $"{UiUrl}?{query}";
            session.Tab = await browser.OpenTabAsync(AccessTokenFile.WithToken(url, session.AccessToken), ct);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }

        return session;
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser != null)
        {
            await _browser.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Prepares before the host starts (what to place in the root), and returns the replacement of the host's registrations (called after the default registrations).
    /// By default, places nothing and replaces nothing (the real observation stack).
    /// </summary>
    private protected virtual Action<IServiceCollection>? PrepareSession(string rootPath) => null;
}
