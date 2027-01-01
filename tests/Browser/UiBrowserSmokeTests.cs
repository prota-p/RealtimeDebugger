using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Smoke of rendering and real input in a real browser (browser tests). Covers only CSS, dimensions and hit tests, which bUnit cannot see.
/// </summary>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiBrowserSmokeTests(LiveBrowserDebuggerHost host)
{
    [Fact]
    public async Task DebuggerApp_ShouldRenderShell_AndAcceptRealInput()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        // 1) All 10 slots are rendered in a real browser (the first render comes after the CDP connection, so wait)
        await cdp.WaitForAsync(
            "document.querySelectorAll('[data-pane]').length",
            value => value == "10",
            ct);

        // 2) The theme tokens and scoped CSS are in effect (the host reads the bundle)
        //    Check by dimensions, not colors. A color may return an intermediate value during the decay animation, so by convention it is not an assertion surface.
        Assert.Equal(
            "22px",
            await cdp.EvaluateAsync("getComputedStyle(document.querySelector('.pane-header')).height", ct));

        // 3) A click at real coordinates passes the hit test and reaches the handler
        await cdp.ClickAsync("[data-pane=Methods] [data-pane-action=collapse]", ct);
        await cdp.WaitForAsync(
            "document.querySelector('[data-pane=Methods]').dataset.collapsed",
            value => value == "true",
            ct);

        // 4) Dragging the splitter moves the real dimensions (the implementation without JS interop works in a real browser)
        await cdp.DragAsync("[data-orientation=vertical]", dx: 120, dy: 0, ct);
        await cdp.WaitForAsync(
            "Math.round(document.querySelector('[data-pane=Explorer]').getBoundingClientRect().width)",
            value => value == "400",
            ct);
    }

    /// <summary>
    /// Checks the statement resolution of Code in a real browser: a real click passes the hit test of nested spans and
    /// reaches the Focus, and the scroll parent is Code itself (the list and line scrolling look at the same container).
    /// Meaning that bUnit can see (data-* values) is left to the integration tests, and only real rendering and real input are checked here.
    /// </summary>
    [Fact]
    public async Task DebuggerApp_ShouldSelectStatement_OnRealClick()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        // Heat is given only to activity in recent ticks. With only the activity right after startup, on a slow CI it cools down before it appears on the screen
        using var pings = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pingTask = DebuggeeLifecycleHelper.SendCommandsUntilCancelledAsync(debuggee, "ping", pings.Token);

        try
        {
            // 1) A heated file appears in the Explorer, and a real click switches Code
            await cdp.WaitForAsync(
                "document.querySelectorAll('[data-scope-kind=file]:not([data-intensity=\"0\"])').length",
                value => value != "0",
                ct);
            await cdp.ClickAsync("[data-scope-kind=file]:not([data-intensity=\"0\"])", ct);

            // 2) What is rendered is the Build Snapshot, and heat is given per statement
            await cdp.WaitForAsync(
                "document.querySelector('[data-pane-content=Code]').dataset.sourceAuthority",
                value => value == "snapshot",
                ct);
            await cdp.WaitForAsync(
                "document.querySelectorAll('[data-stmt-id]:not([data-intensity=\"0\"])').length",
                value => value != "0",
                ct);

            // 3) A click at real coordinates passes through the nested spans and reaches the Focus
            var statementId = await cdp.EvaluateAsync(
                "document.querySelector('[data-stmt-id]:not([data-intensity=\"0\"])').dataset.stmtId",
                ct);
            //    Under load, the pressed statement was sometimes not selected (the cause is not determined; B277). On failure, tells what was hit at the moment of pressing
            await cdp.EvaluateAsync(
                "window.rtdMouseDowns = []; document.addEventListener('mousedown', e => window.rtdMouseDowns.push({ x: e.clientX, y: e.clientY, " +
                "stmt: e.target.closest('[data-stmt-id]')?.dataset.stmtId ?? null, text: e.target.closest('.code-line')?.textContent.slice(0, 40) ?? null }), true)",
                ct);
            var before = await cdp.EvaluateAsync($"JSON.stringify(document.querySelector('[data-stmt-id=\"{statementId}\"]').getBoundingClientRect())", ct);
            await cdp.ClickAsync($"[data-stmt-id=\"{statementId}\"]", ct);
            try
            {
                await cdp.WaitForAsync(
                    $"document.querySelector('[data-stmt-id=\"{statementId}\"]').dataset.selected",
                    value => value == "true",
                    ct);
            }
            catch (TimeoutException ex)
            {
                var after = await cdp.EvaluateAsync(
                    $"JSON.stringify({{ selected: document.querySelector('[data-stmt-id][data-selected=true]')?.dataset.stmtId ?? null, " +
                    $"rect: document.querySelector('[data-stmt-id=\"{statementId}\"]').getBoundingClientRect(), downs: window.rtdMouseDowns }})",
                    ct);
                throw new TimeoutException($"{ex.Message} target {statementId}, rect before click {before}, now {after}", ex);
            }

            // 4) The scroll parent is the VirtualizedList in Code (the container of the rows = the target of the JS that brings the selected line into the visible range)
            Assert.Equal(
                "auto",
                await cdp.EvaluateAsync("getComputedStyle(document.querySelector('.code-view .virtualized-list')).overflowY", ct));

            // 5) The line height matches the constant given to the list (RowHeight.Px = 18), and the total height including the spacers is also a multiple of the line height.
            //    The token --row-height and the C# constant are held separately, so a mismatch is detected here.
            Assert.Equal(
                "18px",
                await cdp.EvaluateAsync("getComputedStyle(document.querySelector('.code-line')).height", ct));
            //    In a short file the content is lower than the container and scrollHeight becomes the container's height, so check by the sum of the heights of the children the list laid out (spacers + lines).
            var contentHeight = (int)double.Parse((await cdp.EvaluateAsync(
                "Array.from(document.querySelector('.code-view .virtualized-list').children).reduce((h, c) => h + c.getBoundingClientRect().height, 0)", ct))!);
            var renderedLines = int.Parse((await cdp.EvaluateAsync("document.querySelectorAll('[data-line]').length", ct))!);
            Assert.Equal(0, contentHeight % 18);
            Assert.True(contentHeight >= renderedLines * 18, $"content height {contentHeight} < rendered {renderedLines} x 18");

            // 6) In a long file (Workload.cs, about 365 lines), the list really thins out: lines in the DOM < all lines, and scrolling to the end makes the last line appear and line 1 disappear
            await cdp.ClickAsync("[data-scope-kind=file][data-file-index=\"1\"]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Code]').dataset.fileIndex", value => value == "1", ct);
            var totalLines = int.Parse((await cdp.EvaluateAsync("document.querySelector('.code-view .virtualized-list').dataset.virtualizedCount", ct))!);
            var renderedOfLong = int.Parse((await cdp.EvaluateAsync("document.querySelectorAll('[data-line]').length", ct))!);
            Assert.True(totalLines > 300, $"expected the long file, got {totalLines} lines");
            Assert.True(renderedOfLong < totalLines, $"The list should render fewer than {totalLines} lines, rendered {renderedOfLong}");
            await cdp.EvaluateAsync("(() => { const el = document.querySelector('.code-view .virtualized-list'); el.scrollTop = el.scrollHeight; return el.scrollTop; })()", ct);
            await cdp.WaitForAsync($"document.querySelector('[data-line=\"{totalLines}\"]') !== null && document.querySelector('[data-line=\"1\"]') === null", value => value == "True", ct);

            // 7) A real click in Methods makes Code bring the first line of that method into the visible range (back from the end to near the beginning).
            //    How far it goes back (whether line 1 is rendered) depends on the height of Code, so only check that the first line is visible in the container.
            await cdp.ClickAsync("[data-method-index=\"2\"]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-method-index=\"2\"]').dataset.selected", value => value == "true", ct);
            // CDP booleans return as "True" / "False" (because the JSON bool is converted to a string).
            await cdp.WaitForAsync(
                """
                (() => {
                    const start = document.querySelector('[data-method-selected=start]');
                    if (!start) { return false; }
                    const view = document.querySelector('.code-view .virtualized-list').getBoundingClientRect();
                    const line = start.getBoundingClientRect();
                    return line.top >= view.top && line.bottom <= view.bottom;
                })()
                """,
                value => value == "True",
                ct);

            await pings.CancelAsync();
            await pingTask;
            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await pings.CancelAsync();
            await pingTask;
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>
    /// Checks held in a real browser: places an indefinite WaitPoint through the Control API, and checks
    /// that the held underline is rendered on the same segment as the heat background (by dimensions, not colors), the count in the status bar,
    /// and that removing the entry releases it and the mark disappears. Meaning (data-* values) is left to the integration tests.
    /// </summary>
    [Fact]
    public async Task DebuggerApp_ShouldDrawHeldOverHeat_WhenInfiniteWaitPointIsSet()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            // 0) Place an indefinite gate on `var command = Console.ReadLine();` (statement 4; fixed in the Map, like the ids existing tests hard-code).
            //    The anchor is added from the connected build, so place it after the project appears in the Explorer (is registered)
            const string programRow = "Array.from(document.querySelectorAll('[data-scope-kind=file]')).find(r => r.querySelector('.scope-label').textContent.endsWith('Program.cs'))";
            await cdp.WaitForAsync($"{programRow} !== undefined", value => value == "True", ct);
            const string gatePath = "/api/config/observation/sets/default/rows/tests%2FDebuggees%2FWorkloadApp/4";
            await AppControlApi.PutAsync(session.ObservationPort, gatePath, """{ "wait": { "ms": "infinite" } }""", ct);

            // 1) Select Program.cs of WorkloadApp (looked up by name, because the first to be heated may be WorkloadLibrary, which is called at startup)
            await cdp.EvaluateAsync($"{programRow}.click()", ct);
            await cdp.WaitForAsync("document.querySelectorAll('[data-stmt-id=\"4\"]').length", value => value != "0", ct);

            // 2) Wait by the Applied Report until the gate takes effect, then send ping once. The ReadLine waiting now started before the application, so it is not held;
            //    ping makes the loop go one iteration, and it is held on entering the next ReadLine statement
            await AppControlApi.WaitForObservationConfigurationAppliedAsync(session.ObservationPort, debuggee.ProcessId, ct);
            await debuggee.SendLineAsync("ping");
            await cdp.WaitForAsync("document.querySelector('[data-stmt-id=\"4\"][data-held=\"true\"]') !== null", value => value == "True", ct);

            // 3) held is an underline painted inside the bottom edge of the span (the same span as the heat background), and a mark after the text of the line (the number of threads). The underline does not change the line height
            Assert.Contains(
                "0px -2px 0px 0px inset",
                await cdp.EvaluateAsync("getComputedStyle(document.querySelector('[data-stmt-id=\"4\"]')).boxShadow", ct));
            Assert.Equal(
                "18px",
                await cdp.EvaluateAsync("getComputedStyle(document.querySelector('[data-stmt-id=\"4\"]').closest('.code-line')).height", ct));
            Assert.Equal(
                "true",
                await cdp.EvaluateAsync("document.querySelector('[data-stmt-id=\"4\"]').closest('.code-line').dataset.held", ct));
            Assert.Equal(
                "1",
                await cdp.EvaluateAsync("document.querySelector('[data-stmt-id=\"4\"]').closest('.code-line').querySelector('[data-held-mark=infinite]').dataset.heldThreads", ct));

            // 4) The status bar shows the number of indefinitely held threads, and a click makes the Focus (selection) jump to that statement. Even when selected, the underline remains inside the selection border
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Status]').dataset.heldInfinite", value => value == "1", ct);
            await cdp.ClickAsync("[data-status=held]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-stmt-id=\"4\"]').dataset.selected", value => value == "true", ct);
            Assert.Contains(
                "0px -3px 0px 0px inset",
                await cdp.EvaluateAsync("getComputedStyle(document.querySelector('[data-stmt-id=\"4\"]')).boxShadow", ct));

            // 5) Removing the entry releases it, and the mark disappears
            await AppControlApi.DeleteAsync(session.ObservationPort, gatePath, ct);
            await cdp.WaitForAsync("document.querySelector('[data-stmt-id=\"4\"][data-held=\"true\"]') === null", value => value == "True", ct);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>Observation Usage: when the run of a real debuggee arrives, usage in the status bar has a number, and pressing it opens the breakdown popover inside the window (it does not stick out even when opened from the bottom edge). Esc closes it.</summary>
    [Fact]
    public async Task DebuggerApp_ShouldShowUsage_AndOpenItsPopoverInsideTheWindow()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            await cdp.WaitForAsync(
                "document.querySelector('[data-status=usage]')?.dataset.usageLevel ?? 'missing'",
                value => value is not ("none" or "missing"),
                ct);
            await cdp.ClickAsync("[data-status=usage]", ct);
            await cdp.WaitForAsync("document.querySelectorAll('[data-usage-popover] [data-usage-run]').length", value => value != "0", ct);

            Assert.Equal(
                "True",
                await cdp.EvaluateAsync("(() => { const r = document.querySelector('[data-usage-popover]').getBoundingClientRect(); return r.top >= 0 && r.bottom <= window.innerHeight && r.height > 0; })()", ct));

            await cdp.EvaluateAsync("document.querySelector('[data-usage-popover]').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))", ct);
            await cdp.WaitForAsync("document.querySelector('[data-usage-popover]') === null", value => value == "True", ct);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>About: opening it with a real click from the toolbar menu (⋯) shows an overlay where the license and the place of the third-party notices can be read, and closing it makes it disappear. The icons are rendered with fill and have dimensions.</summary>
    [Fact]
    public async Task DebuggerApp_ShouldOpenAbout_WithLicense()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        await cdp.WaitForAsync("document.querySelectorAll('[data-pane]').length", value => value == "10", ct);

        // The icon is a 1em square (around 12px; 13 by subpixel rounding) and has real dimensions (0 if the <use> of the sprite is not resolved)
        var iconBox = await cdp.EvaluateAsync("(() => { const r = document.querySelector('[data-toolbar-action=menu] .icon').getBoundingClientRect(); return Math.round(r.width) + 'x' + Math.round(r.height); })()", ct);
        Assert.Matches("^1[1-4]x1[1-4]$", iconBox!);

        await cdp.ClickAsync("[data-toolbar-action=menu]", ct);
        await cdp.WaitForAsync("document.querySelector('[data-toolbar-menu=open]') !== null", value => value == "True", ct);
        await cdp.ClickAsync("[data-toolbar-action=about]", ct);
        await cdp.WaitForAsync("document.querySelector('[data-about=open]') !== null", value => value == "True", ct);
        Assert.Contains("Apache License 2.0", await cdp.EvaluateAsync("document.querySelector('[data-about-notice=license]').textContent", ct));
        Assert.Contains("THIRD-PARTY-NOTICES.txt", await cdp.EvaluateAsync("document.querySelector('[data-about=open]').textContent", ct));

        await cdp.ClickAsync("[data-about-action=close]", ct);
        await cdp.WaitForAsync("document.querySelector('[data-about=open]') === null", value => value == "True", ct);
    }
}
