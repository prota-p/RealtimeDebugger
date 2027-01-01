using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// The hover text of the screen (browser tests): the screen shows the text of what is under the pointer in its own box, and the browser's own hover does not come up beside it.
/// </summary>
/// <remarks>
/// The browser's hover is outside the page and cannot be seen from it, so "does not come up" is read from the `title` being off the element while the box is up.
/// The pointer is a `pointermove` sent to the element.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiHoverTipsBrowserTests(LiveBrowserDebuggerHost host)
{
    private const string Box = "document.querySelector('.hover-tip')";

    private static string MoveOver(string element) =>
        $"(() => {{ const e = {element}; const r = e.getBoundingClientRect(); "
        + "e.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, clientX: r.left + r.width / 2, clientY: r.top + r.height / 2, pointerType: 'mouse' })); return 0; })()";

    [Fact]
    public async Task Pointer_ShouldShowTheTextInTheBoxOfTheScreen_AndPutTheTitleBackOnLeaving()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        // The box is created when the listeners are attached (after the first render).
        const string runs = "document.querySelector('[data-status=runs]')";
        await cdp.WaitForAsync($"{Box} !== null && {runs} !== null", value => value == "True", ct);
        var text = await cdp.EvaluateAsync($"{runs}.getAttribute('title')", ct);
        Assert.False(string.IsNullOrEmpty(text));
        Assert.Equal("True", await cdp.EvaluateAsync($"{Box}.hidden", ct));

        await cdp.EvaluateAsync(MoveOver(runs), ct);
        await cdp.WaitForAsync($"{Box}.hidden", value => value == "False", ct);
        Assert.Equal(text, await cdp.EvaluateAsync($"{Box}.textContent", ct));
        Assert.Equal("False", await cdp.EvaluateAsync($"{runs}.hasAttribute('title')", ct));

        // The box stays inside the window (the status bar is at the bottom edge, so it goes above).
        Assert.Equal("True", await cdp.EvaluateAsync($"(() => {{ const r = {Box}.getBoundingClientRect(); return r.top >= 0 && r.bottom <= window.innerHeight && r.right <= window.innerWidth; }})()", ct));

        // Somewhere without a text: the box goes, and the text is back on the element.
        await cdp.EvaluateAsync(MoveOver("document.querySelector('[data-shell=root]')"), ct);
        Assert.Equal("True", await cdp.EvaluateAsync($"{Box}.hidden", ct));
        Assert.Equal(text, await cdp.EvaluateAsync($"{runs}.getAttribute('title')", ct));
    }

    /// <summary>
    /// Moving inside the same target changes nothing: the box stays, and the `title` stays off the element (were it put back on every move, the browser's hover would come up beside the box).
    /// Moving on to the next target swaps the text, and the first target has its `title` again.
    /// </summary>
    [Fact]
    public async Task MovingInsideATarget_ShouldKeepTheBox_AndMovingOnShouldSwapIt()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        const string runs = "document.querySelector('[data-status=runs]')";
        const string loss = "document.querySelector('[data-status=loss]')";
        await cdp.WaitForAsync($"{Box} !== null && {runs} !== null && {loss} !== null", value => value == "True", ct);
        var runsText = await cdp.EvaluateAsync($"{runs}.getAttribute('title')", ct);
        var lossText = await cdp.EvaluateAsync($"{loss}.getAttribute('title')", ct);

        // Several moves across the target before the rest is over: each must leave the text taken out.
        const string across = "(() => { const e = document.querySelector('[data-status=runs]'); const r = e.getBoundingClientRect(); const out = []; "
            + "for (const f of [0.2, 0.4, 0.6, 0.8]) { e.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, clientX: r.left + r.width * f, clientY: r.top + r.height / 2, pointerType: 'mouse' })); out.push(e.hasAttribute('title')); } "
            + "return out.join(','); })()";
        Assert.Equal("false,false,false,false", await cdp.EvaluateAsync(across, ct));
        await cdp.WaitForAsync($"{Box}.hidden", value => value == "False", ct);
        Assert.Equal("false,false,false,false", await cdp.EvaluateAsync(across, ct));
        Assert.Equal("False", await cdp.EvaluateAsync($"{Box}.hidden", ct));
        Assert.Equal(runsText, await cdp.EvaluateAsync($"{Box}.textContent", ct));

        await cdp.EvaluateAsync(MoveOver(loss), ct);
        await cdp.WaitForAsync($"{Box}.hidden ? '' : {Box}.textContent", value => value == lossText, ct);
        Assert.Equal(runsText, await cdp.EvaluateAsync($"{runs}.getAttribute('title')", ct));
        Assert.Equal("False", await cdp.EvaluateAsync($"{loss}.hasAttribute('title')", ct));
    }

    /// <summary>
    /// The screen is drawn again under a pointer that does not move (a live list): the element that comes under the pointer has its text taken out too, and the box follows.
    /// No pointer event is sent for the second element, as none comes in the browser either.
    /// </summary>
    [Fact]
    public async Task ElementReplacedUnderTheRestingPointer_ShouldBecomeTheTarget()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await cdp.WaitForAsync($"{Box} !== null", value => value == "True", ct);

        // A probe drawn over the screen, so that what is under the point does not depend on the panes.
        const string put = "(text => { document.getElementById('hover-probe')?.remove(); const e = document.createElement('div'); e.id = 'hover-probe'; e.title = text; "
            + "e.style.cssText = 'position:fixed;left:200px;top:200px;width:120px;height:20px;z-index:940'; document.body.appendChild(e); return 0; })";
        const string probe = "document.getElementById('hover-probe')";
        await cdp.EvaluateAsync($"{put}('first')", ct);
        await cdp.EvaluateAsync(MoveOver(probe), ct);
        await cdp.WaitForAsync($"{Box}.hidden ? '' : {Box}.textContent", value => value == "first", ct);

        await cdp.EvaluateAsync($"{put}('second')", ct);

        await cdp.WaitForAsync($"{Box}.hidden ? '' : {Box}.textContent", value => value == "second", ct);
        Assert.Equal("False", await cdp.EvaluateAsync($"{probe}.hasAttribute('title')", ct));

        // A text written again on the same element is taken out as well.
        await cdp.EvaluateAsync($"(() => {{ {probe}.title = 'third'; return 0; }})()", ct);
        await cdp.WaitForAsync($"{Box}.hidden ? '' : {Box}.textContent", value => value == "third", ct);
        Assert.Equal("False", await cdp.EvaluateAsync($"{probe}.hasAttribute('title')", ct));
    }

    /// <summary>After a press the box does not come back while the pointer stays on the target, and the browser's hover does not take its place.</summary>
    [Fact]
    public async Task Press_ShouldHideTheBoxUntilThePointerLeaves()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        const string runs = "document.querySelector('[data-status=runs]')";
        await cdp.WaitForAsync($"{Box} !== null && {runs} !== null", value => value == "True", ct);
        await cdp.EvaluateAsync(MoveOver(runs), ct);
        await cdp.WaitForAsync($"{Box}.hidden", value => value == "False", ct);

        await cdp.EvaluateAsync($"(() => {{ {runs}.dispatchEvent(new PointerEvent('pointerdown', {{ bubbles: true, pointerType: 'mouse' }})); return 0; }})()", ct);
        await cdp.EvaluateAsync(MoveOver(runs), ct);
        // Longer than the rest before a text shows: were it going to come back, it would be up by now.
        await Task.Delay(RealtimeDebugger.UI.Components.Shared.HoverTips.Rest + RealtimeDebugger.UI.Components.Shared.HoverTips.Grace, ct);

        Assert.Equal("True", await cdp.EvaluateAsync($"{Box}.hidden", ct));
        Assert.Equal("False", await cdp.EvaluateAsync($"{runs}.hasAttribute('title')", ct));
    }

    [Fact]
    public async Task Escape_ShouldHideTheBox()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        const string runs = "document.querySelector('[data-status=runs]')";
        await cdp.WaitForAsync($"{Box} !== null && {runs} !== null", value => value == "True", ct);
        await cdp.EvaluateAsync(MoveOver(runs), ct);
        await cdp.WaitForAsync($"{Box}.hidden", value => value == "False", ct);

        await cdp.EvaluateAsync("(() => { document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true })); return 0; })()", ct);

        Assert.Equal("True", await cdp.EvaluateAsync($"{Box}.hidden", ct));
        Assert.Equal("False", await cdp.EvaluateAsync($"{runs}.hasAttribute('title')", ct));
    }
}
