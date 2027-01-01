using RealtimeDebugger.Hosts.App;
using RealtimeDebugger.Tests.Harness.Browser;

namespace RealtimeDebugger.Tests.Browser.Support;

/// <summary>The host and tab for 1 test (<see cref="BrowserDebuggerHost.StartAsync"/>). Disposing closes the tab, stops the host and deletes the root.</summary>
internal sealed class BrowserSession(DebuggerApp app, string rootPath, int observationPort) : IAsyncDisposable
{
    private BrowserTab? _tab;

    /// <summary>The tab that opened the UI.</summary>
    public CdpClient Cdp => (_tab ?? throw new InvalidOperationException("The tab is not open.")).Cdp;

    /// <summary>The Observation port (the Control API is <c>/api</c> on the same endpoint).</summary>
    public int ObservationPort { get; } = observationPort;

    /// <summary>The temporary directory where `.rtd` is placed (the host's <c>--root</c>).</summary>
    public string RootPath { get; } = rootPath;

    /// <summary>The Access Token of this launch of the host (the value added to the URL that opens the tab).</summary>
    public string AccessToken { get; internal set; } = string.Empty;

    internal BrowserTab? Tab
    {
        set => _tab = value;
    }

    /// <summary>Stops the host with the tab (circuit) still open. Disposing closes the tab after that (the second stop of the host does nothing).</summary>
    public Task StopHostWithTabOpenAsync() => app.StopAsync();

    public async ValueTask DisposeAsync()
    {
        if (_tab != null)
        {
            await _tab.DisposeAsync();
        }

        await app.StopAsync();

        try
        {
            Directory.Delete(RootPath, recursive: true);
        }
        catch (IOException)
        {
            // If the deletion fails, it only remains in the temporary folder, and the next test uses another folder.
        }
    }
}
