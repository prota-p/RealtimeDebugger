using System.Text.Json;
using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Property check of pressable elements (browser tests): every visible element with an operation mark (<c>data-*-action</c>) is hit, itself or a descendant, at the coordinates of its center.
/// A button covered by another element or sticking out is not visible to the layers that check meaning (data-* values), and is found only by the dimensions of real rendering and hit tests.
/// </summary>
/// <remarks>
/// The data is a stub (1 run, 1 project, 1 file; <see cref="StubBrowserDebuggerHost"/>). Checks viewports of different widths (1400 and 800), and
/// the whole window and the Recordings list (popover). Elements outside a scroll container (overflow is auto / scroll) are not counted, because they can be reached by scrolling.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.BrowserStub)]
[Trait("Category", "Integration")]
public sealed class UiActionHitTestBrowserTests(StubBrowserDebuggerHost host)
{
    private const int ViewportHeight = 900;

    /// <summary>
    /// For each visible element with an operation mark under the root (the selector of `__ROOT__`), looks up the element hit at the coordinates of its center, and returns those not hit as "element → element hit".
    /// Size 0 (not rendered) and outside a scroll container (reachable by scrolling) are not counted.
    /// </summary>
    private const string HitTestScript =
        """
        (() => {
            const describe = el => {
                if (!el) { return 'nothing'; }
                const data = Array.from(el.attributes).filter(a => a.name.startsWith('data-')).map(a => `[${a.name}=${a.value}]`).join('');
                const pane = el.closest('[data-pane]');
                return el.tagName.toLowerCase() + data + (pane ? ` in pane ${pane.dataset.pane}` : '');
            };
            const isAction = el => Array.from(el.attributes).some(a => /^data-[a-z0-9-]+-action$/.test(a.name));
            const failures = [];
            let checked = 0;
            for (const el of Array.from(document.querySelector('__ROOT__').querySelectorAll('*')).filter(isAction)) {
                const r = el.getBoundingClientRect();
                if (r.width === 0 || r.height === 0 || getComputedStyle(el).visibility === 'hidden') { continue; }
                const x = r.left + r.width / 2;
                const y = r.top + r.height / 2;
                let scrolledAway = false;
                for (let p = el.parentElement; p && !scrolledAway; p = p.parentElement) {
                    const s = getComputedStyle(p);
                    if (/(auto|scroll)/.test(s.overflowX + ' ' + s.overflowY)) {
                        const pr = p.getBoundingClientRect();
                        scrolledAway = x < pr.left || x >= pr.right || y < pr.top || y >= pr.bottom;
                    }
                    // Containers outside a fixed-position box (the backdrop of a dialog) do not clip its contents.
                    if (s.position === 'fixed') { break; }
                }
                if (scrolledAway) { continue; }
                checked++;
                const hit = x >= 0 && y >= 0 && x < innerWidth && y < innerHeight ? document.elementFromPoint(x, y) : null;
                if (!hit || !(hit === el || el.contains(hit))) {
                    failures.push(`${describe(el)} at (${Math.round(x)}, ${Math.round(y)}) -> ${hit ? describe(hit) : 'outside the viewport'}`);
                }
            }
            return JSON.stringify({ checked, failures });
        })()
        """;

    [Fact]
    public async Task ActionElements_ShouldBeHittableAtTheirCenter_AtEachViewportWidth()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;

        // Select the file of the stub run, so that lines (gutter, method bands) are rendered in Code
        await cdp.WaitForAsync("document.querySelectorAll('[data-scope-kind=file]').length", value => value == "1", ct);
        await cdp.ClickAsync("[data-scope-kind=file]", ct);
        await cdp.WaitForAsync("document.querySelectorAll('[data-line]').length", value => value is not (null or "0"), ct);

        var failures = new List<string>();
        foreach (var width in new[] { 1400, 800 })
        {
            await cdp.SetViewportAsync(width, ViewportHeight, ct);
            await cdp.WaitForAsync("innerWidth", value => value == width.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);

            // The whole window, and the Recordings list opened by the Recording side of the source switch (a popover; while it is open the backdrop covers what is behind, so only the inside of the popover is checked).
            await HitTestAsync("main", "body");

            await cdp.ClickAsync("[data-toolbar-action=recordings]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-recordings=open] [data-pane-content=Recordings]') !== null", value => value == "True", ct);
            await HitTestAsync("recordings", "[data-recordings=open]");
            await cdp.ClickAsync("[data-recordings-action=close]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-recordings=open]') === null", value => value == "True", ct);
        }

        Assert.True(failures.Count == 0, "Action elements not hittable at their center:\n" + string.Join('\n', failures.Distinct()));

        async Task HitTestAsync(string view, string root)
        {
            var width = await cdp.EvaluateAsync("innerWidth", ct);
            using var result = JsonDocument.Parse((await cdp.EvaluateAsync(HitTestScript.Replace("__ROOT__", root, StringComparison.Ordinal), ct))!);
            Assert.True(result.RootElement.GetProperty("checked").GetInt32() > 0, $"No action element was checked at width {width}, {view}.");
            failures.AddRange(result.RootElement.GetProperty("failures").EnumerateArray().Select(failure => $"width {width}, {view}: {failure.GetString()}"));
        }
    }
}
