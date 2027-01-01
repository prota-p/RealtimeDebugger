namespace RealtimeDebugger.Tests.Harness.Browser;

/// <summary>One tab of the headless browser (<see cref="HeadlessBrowser"/>). Operate it through <see cref="Cdp"/>; disposing closes the tab.</summary>
internal sealed class BrowserTab(CdpClient cdp, Func<Task> close) : IAsyncDisposable
{
    public CdpClient Cdp { get; } = cdp;

    public async ValueTask DisposeAsync()
    {
        await Cdp.DisposeAsync().ConfigureAwait(false);
        await close().ConfigureAwait(false);
    }
}
