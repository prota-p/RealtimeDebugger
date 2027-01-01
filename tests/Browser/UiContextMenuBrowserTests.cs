using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Right-click on the screen (browser tests): the browser's menu is suppressed everywhere, also where there is no target, and is kept only in text inputs and with Shift.
/// </summary>
/// <remarks>
/// Whether the browser would show its menu is read from whether the default of a `contextmenu` event sent by the right button was prevented (the menu itself is outside the page and cannot be seen from it).
/// That RTD's menu appears over a target is checked by the tests that open it (for example <see cref="UiWatchExpressionExtentBrowserTests"/>).
/// </remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiContextMenuBrowserTests(LiveBrowserDebuggerHost host)
{
    // Sends a right-button contextmenu to the element and returns whether its default was prevented ("True" / "False").
    private static string Prevented(string element, bool shift = false) =>
        $"(() => {{ const e = new MouseEvent('contextmenu', {{ bubbles: true, cancelable: true, button: 2, shiftKey: {(shift ? "true" : "false")} }}); "
        + $"{element}.dispatchEvent(e); return e.defaultPrevented; }})()";

    [Fact]
    public async Task RightClick_ShouldSuppressTheBrowserMenuEverywhere_ExceptInTextInputsAndWithShift()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        // The listener is attached after the first render; the always-on group of the Observation Sets pane is on the screen from the start and is not a target.
        const string noTarget = "document.querySelector('[data-config-group=always] .configuration-group-label')";
        await cdp.WaitForAsync($"{noTarget} !== null", value => value == "True", ct);
        Assert.Equal("0", await cdp.EvaluateAsync($"{noTarget}.closest('[data-op-target]') === null ? 0 : 1", ct));
        await cdp.WaitForAsync(Prevented(noTarget), value => value == "True", ct);

        Assert.Equal("False", await cdp.EvaluateAsync(Prevented(noTarget, shift: true), ct));

        const string field = "(() => { const i = document.createElement('input'); i.id = 'context-menu-probe'; document.body.appendChild(i); return i; })()";
        Assert.Equal("False", await cdp.EvaluateAsync(Prevented(field), ct));
    }
}
