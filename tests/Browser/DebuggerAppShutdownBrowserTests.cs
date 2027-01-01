using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Checks the debugger's stop with a real browser: when the stop starts, SignalR closes the circuit, but the browser reconnects right away.
/// If the UI endpoint accepts that reconnection, Kestrel's stop does not end until the grace period is used up and the connection is cut.
/// </summary>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class DebuggerAppShutdownBrowserTests(LiveBrowserDebuggerHost host)
{
    [Fact]
    public async Task DebuggerApp_ShouldStopPromptly_WhileUiCircuitIsConnected()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        // Make the grace period long, to tell whether it stopped by relying on the grace period apart from wall clock speed (on a slow CI even the normal case takes several seconds)
        await using var session = await host.StartAsync(
            configure: services => services.Configure<HostOptions>(options => options.ShutdownTimeout = TestShutdownGrace));

        // The circuit is connected and rendering has arrived (the 10 slots first appear with the interactive render)
        await session.Cdp.WaitForAsync("document.querySelectorAll('[data-pane]').length", value => value == "10", ct);

        var stopwatch = Stopwatch.StartNew();
        await session.StopHostWithTabOpenAsync();
        stopwatch.Stop();

        // If the reconnection is rejected, it ends without waiting for the grace period (a safeguard). If it relies on the grace period to stop, it ends after using it up
        Assert.True(
            stopwatch.Elapsed < TestShutdownGrace / 2,
            $"The host took {stopwatch.Elapsed.TotalSeconds:F1}s to stop with the UI circuit connected (grace {TestShutdownGrace.TotalSeconds:F0}s).");
    }

    private static readonly TimeSpan TestShutdownGrace = TimeSpan.FromSeconds(30);
}
