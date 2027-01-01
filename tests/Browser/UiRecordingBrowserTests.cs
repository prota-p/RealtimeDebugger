using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Checks the Recording UI in a real browser (browser tests): clicks at real coordinates reach the handlers of the Freeze button, the Recordings list opened by the source button, its rows and the click area of the timeline,
/// and the waited underline is really rendered. The meaning of the DOM (data-* values) is left to the integration tests.
/// </summary>
/// <remarks>Freeze writes to <c>.rtd/recordings/</c> in the root of the test (a temporary directory). The list starts empty.</remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiRecordingBrowserTests(LiveBrowserDebuggerHost host)
{
    /// <summary>Runs all with real clicks: Freeze on the toolbar → the Recordings list by the source button → open → seek on the timeline → return with the LIVE side on the toolbar and `Latest` → pin by clicking the live strip (no Freeze).</summary>
    [Fact]
    public async Task DebuggerApp_ShouldFreezeOpenAndSeek_OnRealClicks()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        // The test debuggee does nothing unless commands are sent (ticks without activity are not in the range of a Recording, and a Freeze would give [1, 1]).
        // To make the contents of the Freeze and a place to press on the live strip, keep the loop running throughout the test.
        using var traceCommandCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var traceCommandTask = DebuggeeLifecycleHelper.SendTraceCommandsUntilCancelledAsync(debuggee, traceCommandCts.Token);
        try
        {
            // 0) When the run is observed, select a file in the Explorer (the timeline is in the empty state until the project of the Focus is decided). Once the window is rendered, there are contents to Freeze
            await cdp.WaitForAsync(
                "document.querySelectorAll('[data-scope-kind=file]:not([data-intensity=\"0\"])').length",
                value => value != "0",
                ct);
            await cdp.ClickAsync("[data-scope-kind=file]:not([data-intensity=\"0\"])", ct);
            await cdp.WaitForAsync(
                "document.querySelector('[data-pane-content=Timeline]').dataset.tickTo",
                value => value is not (null or "") && ulong.Parse(value) > 20,
                ct);

            // 1) A real click on Freeze on the toolbar → the Recordings list by a real click on the Recording side of the source switch → a row appears
            await cdp.ClickAsync("[data-toolbar-action=freeze]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-toolbar-action=freeze]').dataset.pending", value => value is null or "", ct);
            Assert.Null(await cdp.EvaluateAsync("document.querySelector('[data-toolbar-action=freeze]').dataset.freezeFailed", ct));

            await cdp.ClickAsync("[data-toolbar-action=recordings]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-recordings=open] [data-pane-content=Recordings]') !== null", value => value == "True", ct);
            // 2) A real click on the row just frozen (the list starts empty, so the only row) → the toolbar goes to Recording mode and shows the Recording of that row
            // If the list is read before the writing is finished (the table of contents), the Recording being written is listed as a "being written" row (with no way to open it). Wait until the reload after the Freeze makes it a row that can be opened
            // (pending on the button is set after the round trip of the click, so waiting for it does not wait for the end of the Freeze).
            var firstRecordingId = await cdp.WaitForAsync(
                "document.querySelector('[data-recording-row]:not([data-recording-unreadable]):not([data-recording-writing])')?.dataset.recordingId ?? ''",
                value => !string.IsNullOrEmpty(value),
                ct);
            Assert.Equal("1", await cdp.EvaluateAsync("document.querySelectorAll('[data-recording-row]').length", ct));
            await cdp.ClickAsync($"[data-recording-row][data-recording-id=\"{firstRecordingId}\"]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Toolbar]').dataset.mode", value => value == "recording", ct);
            Assert.Equal(firstRecordingId, await cdp.EvaluateAsync("document.querySelector('[data-pane-content=Toolbar]').dataset.recordingId", ct));
            await cdp.WaitForAsync("document.querySelector('[data-recordings=open]') === null", value => value == "True", ct);

            // 3) In the Recording, a real click on the click area of the timeline → the cursor moves and matches the Focus tick in the status bar
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Timeline]').dataset.cursorTick", value => value is not (null or ""), ct);
            var cursorBefore = await cdp.EvaluateAsync("document.querySelector('[data-pane-content=Timeline]').dataset.cursorTick", ct);
            await cdp.ClickAsync("[data-timeline-click]", ct);
            await cdp.WaitForAsync(
                "document.querySelector('[data-pane-content=Timeline]').dataset.cursorTick",
                value => value != cursorBefore,
                ct);
            await cdp.WaitForAsync(
                "document.querySelector('[data-pane-content=Timeline]').dataset.cursorTick === document.querySelector('[data-focus-tick]').dataset.focusTick",
                value => value == "True",
                ct);

            // 4) Return to LIVE with the LIVE side on the toolbar. It is the same run, so the pinned tick is carried over, and the toolbar says "pinned". A real click on `Latest` at the right end returns to the latest
            const string timePosition = "document.querySelector('.toolbar-time').dataset.timePosition";
            await cdp.ClickAsync("[data-toolbar-action=live]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Toolbar]').dataset.mode", value => value == "live", ct);
            await cdp.WaitForAsync(timePosition, value => value == "pinned", ct);
            await cdp.ClickAsync("[data-timeline-action=latest]", ct);
            await cdp.WaitForAsync(timePosition, value => value == "latest", ct);
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Timeline]').dataset.following", value => value == "true", ct);

            // 5) A real click on the live strip → pins to that tick without a Freeze (the source stays LIVE; no Recording is added)
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Timeline]').dataset.seekable", value => value == "true", ct);
            await cdp.ClickAsync("[data-timeline-click]", ct);
            await cdp.WaitForAsync(timePosition, value => value == "pinned", ct);
            Assert.Equal("live", await cdp.EvaluateAsync("document.querySelector('[data-pane-content=Toolbar]').dataset.mode", ct));
            // The pinned tick aligns with the cursor and the Focus tick in the status bar (the live tick keeps advancing).
            await cdp.WaitForAsync(
                "document.querySelector('[data-pane-content=Timeline]').dataset.cursorTick === document.querySelector('.toolbar-time').dataset.pinnedTick"
                + " && document.querySelector('[data-focus-tick]').dataset.focusTick === document.querySelector('.toolbar-time').dataset.pinnedTick",
                value => value == "True",
                ct);
            // No Recording was added (open the list and count, and close it with the close button).
            await cdp.ClickAsync("[data-toolbar-action=recordings]", ct);
            await cdp.WaitForAsync("document.querySelectorAll('[data-recording-row]').length", value => value == "1", ct);
            await cdp.ClickAsync("[data-recordings-action=close]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-recordings=open]') === null", value => value == "True", ct);

            await traceCommandCts.CancelAsync();
            await traceCommandTask;
            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await traceCommandCts.CancelAsync();
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>
    /// Real rendering of waited (the wait of a finite WaitPoint): rendered in a form (dotted underline) different from the solid line of held, and its color is that of the dedicated token
    /// resolved by <c>color-mix()</c> (not the text color = the declaration is not discarded). The level of darkness itself moves by decay, so it is not checked.
    /// </summary>
    [Fact]
    public async Task DebuggerApp_ShouldDrawWaitedUnderline_WhenFiniteWaitPointIsSet()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            // 0) Place a finite gate on `var command = Console.ReadLine();` (statement 4; the same id as the other browser tests)
            //    The anchor is added from the connected build, so place it after the project appears in the Explorer (is registered)
            const string programRow = "Array.from(document.querySelectorAll('[data-scope-kind=file]')).find(r => r.querySelector('.scope-label').textContent.endsWith('Program.cs'))";
            await cdp.WaitForAsync($"{programRow} !== undefined", value => value == "True", ct);
            const string gatePath = "/api/config/observation/sets/default/rows/tests%2FDebuggees%2FWorkloadApp/4";
            await AppControlApi.PutAsync(session.ObservationPort, gatePath, """{ "wait": { "ms": 300 } }""", ct);
            await AppControlApi.WaitForObservationConfigurationAppliedAsync(session.ObservationPort, debuggee.ProcessId, ct);

            // 1) Select Program.cs of WorkloadApp (looked up by name; the first to be heated may be WorkloadLibrary)
            await cdp.EvaluateAsync($"{programRow}.click()", ct);
            await cdp.WaitForAsync("document.querySelectorAll('[data-stmt-id=\"4\"]').length", value => value != "0", ct);

            // 2) Run the loop to reach the gate. The mark appears only for the latest 10 ticks (1 second), so keep sending while checking
            //    Even for a finite wait, held (solid line) wins while waiting, so read between waits (a time when it is not held).
            //    Sending at an interval shorter than the wait (300 ms) piles up input, and the next wait starts right after leaving one, so send one at a time at an interval longer than the wait
            const string segment = "document.querySelector('[data-stmt-id=\"4\"][data-waited=\"true\"]:not([data-held=\"true\"])')";
            using (var pingCommands = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var pingCommandTask = SendSpacedPingsAsync(debuggee, pingCommands.Token);
                try
                {
                    // The mark disappears on leaving the window (10 ticks) and is set again at the next wait. Reading its existence and its appearance separately would read an element that disappeared in between.
                    // So read everything including the appearance within 1 evaluation while the mark is set (when there is no mark, the result is empty, and it waits again)
                    var drawn = await cdp.WaitForAsync(
                        $$"""
                        (() => {
                            const segment = {{segment}};
                            if (segment === null) return '';
                            const style = getComputedStyle(segment);
                            return JSON.stringify({
                                line: style.textDecorationLine,
                                style: style.textDecorationStyle,
                                colorIsText: style.textDecorationColor === style.color,
                                lineHeight: getComputedStyle(segment.closest('.code-line')).height,
                            });
                        })()
                        """,
                        value => !string.IsNullOrEmpty(value),
                        ct);
                    using var style = System.Text.Json.JsonDocument.Parse(drawn!);

                    // 3) A dotted underline, and the color is not the text color (color-mix() is resolved = the declaration is not invalid and has not fallen back to currentColor)
                    Assert.Equal("underline", style.RootElement.GetProperty("line").GetString());
                    Assert.Equal("dotted", style.RootElement.GetProperty("style").GetString());
                    Assert.False(style.RootElement.GetProperty("colorIsText").GetBoolean());
                    // The underline does not change the line height (the same promise as held).
                    Assert.Equal("18px", style.RootElement.GetProperty("lineHeight").GetString());
                }
                finally
                {
                    await pingCommands.CancelAsync();
                    await pingCommandTask;
                }
            }

            // 4) When the entry is removed and the waits stop, the mark disappears on leaving the window (10 ticks)
            await AppControlApi.DeleteAsync(session.ObservationPort, gatePath, ct);
            await cdp.WaitForAsync("document.querySelector('[data-stmt-id=\"4\"][data-waited=\"true\"]') === null", value => value == "True", ct);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>Sends ping one at a time at an interval longer than the wait, until stopped (<see cref="TestTimeouts.CommandIntervalAcrossWait"/>).</summary>
    private static async Task SendSpacedPingsAsync(DebuggeeProcessHandle debuggee, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await debuggee.SendLineAsync("ping");
                await Task.Delay(TestTimeouts.CommandIntervalAcrossWait, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
