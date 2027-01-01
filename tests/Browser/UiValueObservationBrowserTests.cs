using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Checks the value observation UI in a real browser (browser tests).
/// </summary>
/// <remarks>
/// Checks the real scrolling of Trace Log tail following and its release, that inline latest values do not overflow the line,
/// that the host does not crash even when a statement click makes the Trace Log 0 rows (prevents recurrence of a bug that crashed on the rerender right after filtering), and that Inspect in Values shows LIVE in a real browser.
/// Meaning (data-* values) is left to the unit and integration tests, and only real rendering, real scrolling and real input are checked here.
/// The configuration is placed through the Control API. It is written to `.rtd/config/` in the root of the test (a temporary directory), and starts empty for each test.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiValueObservationBrowserTests(LiveBrowserDebuggerHost host)
{
    private const string TraceLogList = "document.querySelector('.trace-log .virtualized-list')";

    /// <summary>
    /// The window of the negative check ("the host does not crash"). The bug happened on the rerender right after filtering, so it is enough to watch for 1 second, in which the live rerender (10 Hz) goes around many times.
    /// </summary>
    private static readonly TimeSpan HostSurvivalWindow = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task DebuggerApp_ShouldFollowTraceLogTail_DrawInlineValues_AndInspectLive()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            // 1) Place Tracepoints on all statements of the test debuggee (full set replacement by the Control API).
            //    The anchors are added from the connected build, so place them after the project appears in the Explorer (is registered)
            const string programRow = "Array.from(document.querySelectorAll('[data-scope-kind=file]')).find(r => r.querySelector('.scope-label').textContent.endsWith('Program.cs'))";
            await cdp.WaitForAsync($"{programRow} !== undefined", value => value == "True", ct);
            await AppControlApi.PutAsync(session.ObservationPort, "/api/config/observation/sets/default", AllStatementsTracepoints(FindSolutionRoot()), ct);
            await AppControlApi.WaitForObservationConfigurationAppliedAsync(session.ObservationPort, debuggee.ProcessId, ct);

            // 2) Place the run / file of the Focus (click Program.cs in the Explorer; without a Focus the Trace Log stays in the empty state)
            await cdp.EvaluateAsync($"{programRow}.click()", ct);
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=Code]').dataset.fileIndex", value => value != "", ct);

            // 3) Continuing to send trace commands makes hit rows flow in the Trace Log; the rows have equal height (18px) and the container is the scroll parent
            await BrowserTrace.SendTraceUntilAsync(cdp, debuggee, "document.querySelectorAll('[data-row-kind=hit]').length", value => value != "0", ct);
            Assert.Equal("18px", await cdp.EvaluateAsync("getComputedStyle(document.querySelector('.trace-row')).height", ct));
            Assert.Equal("auto", await cdp.EvaluateAsync($"getComputedStyle({TraceLogList}).overflowY", ct));

            // 4) Tail following: let rows flow until they exceed the container, and the scroll position sticks to the end
            await BrowserTrace.SendTraceUntilAsync(cdp, debuggee, $"{TraceLogList}.scrollHeight > {TraceLogList}.clientHeight + 18", value => value == "True", ct);
            await cdp.WaitForAsync(IsAtEnd, value => value == "True", ct);
            Assert.Equal("true", await cdp.EvaluateAsync("document.querySelector('[data-pane-content=TraceLog]').dataset.follow", ct));
            var tailTop = (await cdp.EvaluateAsync($"{TraceLogList}.scrollTop", ct))!;

            // 4b) Scrolling up releases the following, and later hits do not move the position. The follow toggle returns to the end
            //     While following, every rerender (10 Hz) moves to the end, so if it is moved back before the scroll is judged, the following is not released.
            //     As when a person keeps scrolling up, keep returning to the top until it is released.
            await cdp.WaitForAsync(
                $"(() => {{ {TraceLogList}.scrollTop = 0; return document.querySelector('[data-pane-content=TraceLog]').dataset.follow; }})()",
                value => value == "false",
                ct);
            //     That later hits arrived is checked by the increase in the total number of Trace Log rows (rows in the DOM do not increase, because the list renders only the visible range)
            var rowsBefore = int.Parse((await cdp.EvaluateAsync(TraceLogRowCount, ct))!);
            await BrowserTrace.SendTraceUntilAsync(cdp, debuggee, TraceLogRowCount, value => int.Parse(value!) > rowsBefore, ct);
            Assert.Equal("0", await cdp.EvaluateAsync($"{TraceLogList}.scrollTop", ct));

            //     Even when a move to the end issued before the release (its condition is the end position it moved to before the release) arrives after the release, the position does not move (directly causes the form that returned to the end and failed on CI)
            await cdp.EvaluateAsync(
                $"import('{VirtualizedListModule}').then(m => {{ m.scrollToEnd({TraceLogList}, {tailTop}); window.rtdLateScrollDone = true; }})",
                ct);
            await cdp.WaitForAsync("String(window.rtdLateScrollDone === true)", value => value == "true", ct);
            Assert.Equal("0", await cdp.EvaluateAsync($"{TraceLogList}.scrollTop", ct));
            Assert.Equal("false", await cdp.EvaluateAsync("document.querySelector('[data-pane-content=TraceLog]').dataset.follow", ct));

            await cdp.ClickAsync("[data-trace-log-action=latest]", ct);
            await cdp.WaitForAsync(IsAtEnd, value => value == "True", ct);

            // 5) Select a heated statement (try in order until one shows recorded values in Values; a statement with empty Locals has no values)
            //    Collect only the statements of Code (`data-stmt-id` is also on Trace Log rows, which have no heat and so always match).
            //    Heat cools down in 10 ticks, so collect while continuing to send trace commands (after cooling down, no statement of Code matches)
            var heatedStatements = await BrowserTrace.SendTraceUntilAsync(
                cdp,
                debuggee,
                "Array.from(document.querySelectorAll('.code-segment[data-stmt-id]:not([data-intensity=\"0\"])')).map(s => s.dataset.stmtId).join(',')",
                value => !string.IsNullOrEmpty(value),
                ct);
            var heated = heatedStatements!.Split(',', StringSplitOptions.RemoveEmptyEntries).Distinct().Take(8).ToList();
            string? statementId = null;
            foreach (var candidate in heated)
            {
                await cdp.ClickAsync($".code-segment[data-stmt-id=\"{candidate}\"]", ct);
                await cdp.WaitForAsync($"document.querySelector('.code-segment[data-stmt-id=\"{candidate}\"]').dataset.selected", value => value == "true", ct);
                await cdp.WaitForAsync("document.querySelector('[data-pane-content=Values]').dataset.valuesState", value => value is "recorded" or "noHit", ct);
                if (await cdp.EvaluateAsync("document.querySelectorAll('[data-var-expr]').length", ct) != "0")
                {
                    statementId = candidate;
                    break;
                }
            }

            Assert.NotNull(statementId);

            // 6) Inline latest values are on the line of the selected statement (mixed mode: Locals are also shown only while selected), and do not overflow the right end of the line
            await cdp.WaitForAsync($"document.querySelectorAll('.inline-group[data-inline-stmt-id=\"{statementId}\"]').length", value => value != "0", ct);
            Assert.Equal(
                "True",
                await cdp.EvaluateAsync(
                    "Array.from(document.querySelectorAll('.code-inline-values')).every(v => v.getBoundingClientRect().right <= v.closest('.code-line').getBoundingClientRect().right + 1)",
                    ct));

            // 7) Pressing the statement level of the breadcrumb filters the Trace Log to that statement (it may become 0 rows). The host does not crash and rendering continues (prevents recurrence of the bug that crashed on the rerender right after filtering)
            await cdp.ClickAsync("[data-crumbs=place] [data-crumb=statement]", ct);
            await cdp.WaitForAsync("document.querySelector('[data-pane-content=TraceLog]').dataset.placeDepth", value => value == "statement", ct);
            // Negative check (the host does not crash)
            await Task.Delay(HostSurvivalWindow, ct);
            Assert.Equal("10", await cdp.EvaluateAsync("document.querySelectorAll('[data-pane]').length", ct));

            // 8) If Values has an Object, ▸ shows the boundary row, and ▸ on the boundary row makes Inspect show the LIVE children through the real browser
            if (await cdp.EvaluateAsync("document.querySelector('[data-var-kind=object] [data-row-action=expand]') !== null", ct) == "True")
            {
                await cdp.ClickAsync("[data-var-kind=object] [data-row-action=expand]", ct);
                await cdp.WaitForAsync("document.querySelectorAll('[data-var-group=live-boundary]').length", value => value != "0", ct);
                await cdp.ClickAsync("[data-var-group=live-boundary] [data-row-action=expand]", ct);
                await cdp.WaitForAsync("document.querySelectorAll('[data-source=live][data-var-expr]').length", value => value != "0", ct);
            }

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }

    private const string IsAtEnd = TraceLogList + ".scrollTop + " + TraceLogList + ".clientHeight >= " + TraceLogList + ".scrollHeight - 1";

    private const string VirtualizedListModule = "./_content/RealtimeDebugger.UI/Components/Shared/VirtualizedList.razor.js";

    private const string TraceLogRowCount ="document.querySelector('[data-pane-content=TraceLog]').dataset.rowCount";

    /// <summary>Reads all statement ids from the Instrumentation Map of the test debuggee (embedded in the instrumented DLL), and makes the body of the full set replacement (the debugger adds the anchors).</summary>
    private static string AllStatementsTracepoints(string solutionRoot)
    {
        var assemblyPath = Directory.EnumerateFiles(
                Path.Combine(solutionRoot, "tests", "Debuggees", "WorkloadApp", "bin"), "WorkloadApp.dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault() ?? throw new InvalidOperationException("The test debuggee was not found. Build it first.");
        var statementCount = IlEngineHarness.ReadEmbeddedMap(assemblyPath).StatementMappings.Count;

        var rows = string.Join(", ", Enumerable.Range(0, statementCount).Select(id => $$$"""{ "project": "tests/Debuggees/WorkloadApp", "statementId": {{{id}}}, "trace": { } }"""));
        return $$$"""{ "rows": [ {{{rows}}} ] }""";
    }

    /// <summary>The root of the repository (to read the Instrumentation Map in the build output of the test debuggee).</summary>
    private static string FindSolutionRoot()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "RealtimeDebugger.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Solution root not found.");
    }
}
