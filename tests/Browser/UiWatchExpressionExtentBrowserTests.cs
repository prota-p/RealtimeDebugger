using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Writes an extent on the screen (browser tests): writing `elements` in `Extent…` of the expression's menu shows a mark on the expression row in Values,
/// elements are recorded from the next hit, and 1 row of the Trace Log becomes the compact text (`(250) [0, 1, 2, …]`).
/// </summary>
/// <remarks>
/// Meaning (Projection, how the text is made) is left to the unit tests, and this checks that it all connects from input in a real browser (field, Enter) to the acceptance of the configuration, the capture in the debuggee and the rendering.
/// The configuration is placed through the Control API. It is written to `.rtd/config/` in the root of the test (a temporary directory), and starts empty for each test.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiWatchExpressionExtentBrowserTests(LiveBrowserDebuggerHost host)
{
    private const string Project = "tests/Debuggees/WorkloadApp";
    private const string Numbers = "payload.Collections.Numbers";
    private const string WatchRow = $"[data-origin='watch-expression'][data-var-expr='{Numbers}']";

    [Fact]
    public async Task ExtentPopover_ShouldMarkTheExpression_AndRecordElementsShownCompactInTheTraceLog()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            // 1) Open Program.cs, and place a summary-only expression on the statement that has `payload` in Locals (the statement after the one that made payload)
            const string programRow = "Array.from(document.querySelectorAll('[data-scope-kind=file]')).find(r => r.querySelector('.scope-label').textContent.endsWith('Program.cs'))";
            await cdp.WaitForAsync($"{programRow} !== undefined", value => value == "True", ct);
            await cdp.EvaluateAsync($"{programRow}.click()", ct);
            const string statementOfResult =
                "(Array.from(document.querySelectorAll('.code-line')).find(l => l.textContent.includes('var result = WorkloadLibrary'))?.querySelector('.code-segment[data-stmt-id]')?.dataset.stmtId ?? '')";
            var statementId = await cdp.WaitForAsync(statementOfResult, value => !string.IsNullOrEmpty(value), ct);
            await AppControlApi.PutAsync(
                session.ObservationPort,
                "/api/config/observation/sets/default",
                $$$"""{ "rows": [ { "project": "{{{Project}}}", "statementId": {{{statementId}}}, "trace": { "expressions": [ { "expression": "{{{Numbers}}}" } ] } } ] }""",
                ct);
            await AppControlApi.WaitForObservationConfigurationAppliedAsync(session.ObservationPort, debuggee.ProcessId, ct);

            // 2) Select that statement; when a hit arrives, the expression row appears in Values (summary only, so there is no mark, and the Trace Log row stays the summary)
            await cdp.EvaluateAsync($"document.querySelector('.code-segment[data-stmt-id=\"{statementId}\"]').scrollIntoView({{ block: 'center' }})", ct);
            await cdp.ClickAsync($".code-segment[data-stmt-id=\"{statementId}\"]", ct);
            await BrowserTrace.SendTraceUntilAsync(cdp, debuggee, $"document.querySelectorAll(\"{WatchRow}\").length", value => value != "0", ct);
            Assert.Equal("0", await cdp.EvaluateAsync($"document.querySelectorAll(\"{WatchRow} [data-extent]\").length", ct));

            // 3) Open `Extent…` from the menu of the expression row, write 3 in `Elements` and press Enter (the popover stays open)
            // Right after the row appears, rerenders continue, and a right click sent in that time goes to the handler of the old row and is discarded. Resend until the menu appears (resending to an open menu only reopens the same menu).
            await cdp.WaitForAsync(
                "(() => { const items = document.querySelectorAll('[data-operation=expressionExtent]').length; "
                + $"if (items === 0) {{ document.querySelector(\"{WatchRow}\")?.dispatchEvent(new MouseEvent('contextmenu', {{ bubbles: true, clientX: 200, clientY: 200 }})); }} "
                + "return items; })()",
                value => value == "1",
                ct);
            await cdp.ClickAsync("[data-operation=expressionExtent]", ct);
            await cdp.WaitForAsync("document.querySelectorAll('[data-extent-popover]').length", value => value == "1", ct);
            await cdp.ClickAsync("[data-extent-field=elements]", ct);
            await cdp.TypeAsync("3", ct);
            await cdp.WaitForAsync("document.querySelector('[data-extent-field=elements]').value", value => value == "3", ct);
            await cdp.PressEnterAsync(ct);

            // 4) When the acceptance completes one round and returns, a mark appears on the expression row in Values (the number is on hover)
            await cdp.WaitForAsync($"document.querySelector(\"{WatchRow} [data-extent]\")?.getAttribute('title') ?? ''", value => value!.Contains("elements 3", StringComparison.Ordinal), ct);
            Assert.Equal("3", await cdp.EvaluateAsync("document.querySelector('[data-extent-field=elements]').value", ct));

            // 5) Elements are recorded from the next hit, and 1 hit row of the Trace Log becomes the compact text
            var compact = await BrowserTrace.SendTraceUntilAsync(
                cdp,
                debuggee,
                $"Array.from(document.querySelectorAll('[data-row-kind=hit] .trace-value[data-name=\"{Numbers}\"] .value-text')).map(v => v.textContent).find(t => t.startsWith('(')) ?? ''",
                value => !string.IsNullOrEmpty(value),
                ct);
            Assert.Equal("(250) [0, 1, 2, …]", compact);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }
}
