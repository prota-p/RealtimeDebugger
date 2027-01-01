using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Receiving the Access Token in a real browser: the UI opened with <c>?token=</c> is rendered, the value disappears from the address, and it still works after a reload (by the cookie).
/// The value does not appear in the host's log (sent to the diagnostics buffer at the same level as the host's default) from startup through the page load and the circuit.
/// </summary>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiAccessTokenBrowserTests(LiveBrowserDebuggerHost host)
{
    [Fact]
    [Trait("Threat", "port-token")]
    public async Task UiOpenedWithToken_ShouldDropTokenFromAddress_AndSurviveReload()
    {
        host.RequireBrowser();
        var ct = TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await cdp.WaitForAsync("document.querySelectorAll('[data-pane]').length", value => value == "10", ct);

        Assert.Equal(string.Empty, await cdp.EvaluateAsync("location.search", ct));

        // Mark the document before the reload, and wait until a new document without the mark finishes rendering.
        await cdp.EvaluateAsync("window.__rtdBeforeReload = true; location.reload(); 'reloading'", ct);
        await cdp.WaitForAsync(
            "window.__rtdBeforeReload === undefined ? document.querySelectorAll('[data-pane]').length : -1",
            value => value == "10",
            ct);
    }

    [Fact]
    [Trait("Threat", "port-token")]
    public async Task HostLog_ShouldNotContainToken_FromStartupToCircuit()
    {
        host.RequireBrowser();
        var ct = TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        await session.Cdp.WaitForAsync("document.querySelectorAll('[data-pane]').length", value => value == "10", ct);

        var (lines, _) = IntegrationDiagnostics.BufferOf(DebuggeeIntegrationCollections.Browser).Snapshot();
        // Positive control: the log flows to this buffer (there is a line that writes the storage location of the file at startup).
        Assert.Contains(lines, line => line.Contains("Access token file:", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains(session.AccessToken, StringComparison.Ordinal));
    }
}
