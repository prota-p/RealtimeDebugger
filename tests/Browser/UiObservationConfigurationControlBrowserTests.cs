using System.Text;
using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Harness.Browser;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// Checks the configuration and control UI in a real browser (browser tests): a real click on the gutter passes the hit test of its coordinates and changes the configuration,
/// Observation Sets in the lower area lines up in real dimensions, and the rejection notice bar appears.
/// </summary>
/// <remarks>
/// Meaning (data-* values) is left to the unit and integration tests, and only real rendering, real input and real dimensions are checked here. The sending mark (data-pending) is not rendered for even
/// 1 frame when the acceptance completes synchronously, so it cannot be asserted on a real machine, and the unit tests pin it with an uncompleted response.
/// The configuration is written to `config/observation/sets/` in the root of the test (a temporary directory), and starts empty for each test.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class UiObservationConfigurationControlBrowserTests(LiveBrowserDebuggerHost host)
{
    /// <summary>`var command = Console.ReadLine();` of WorkloadApp (a fixed id in the Map, like the other browser tests).</summary>
    private const int GateStatementId = 4;

    private static readonly string GateRowPath = $"/api/config/observation/sets/default/rows/tests%2FDebuggees%2FWorkloadApp/{GateStatementId}";

    /// <summary>The Program.cs row of the Explorer (appears when the project is registered).</summary>
    private const string ProgramFileRow = "Array.from(document.querySelectorAll('[data-scope-kind=file]')).find(r => r.querySelector('.scope-label').textContent.endsWith('Program.cs'))";

    /// <summary>A real click on the gutter sets a Tracepoint (none → bound), and another click removes it (bound → none).</summary>
    [Fact]
    public async Task DebuggerApp_ShouldToggleTracepointFromGutter()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            var gutter = await SelectProgramFileAndFindGutterAsync(cdp, "T", ct);

            // 1) Real click → acceptance → the loop completes one round and the binding returns as bound
            await cdp.ClickAsync(gutter, ct);
            await cdp.WaitForAsync($"document.querySelector('{gutter}').dataset.binding", value => value == "bound", ct);

            // 2) Another real click removes it (a slot without a mark = none; the hit area remains even without a mark)
            await cdp.ClickAsync(gutter, ct);
            await cdp.WaitForAsync($"document.querySelector('{gutter}').dataset.binding", value => value == "none", ct);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>Rows line up in real dimensions (row height) in Observation Sets in the lower area, and a rejection appears as a notice bar.</summary>
    [Fact]
    public async Task DebuggerApp_ShouldShowObservationSetRows_AndRejectionBand()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var session = await host.StartAsync();
        var cdp = session.Cdp;
        await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        try
        {
            // 1) Place 1 intent (it would be the same from the UI, but what to check here is the rendering of the list, so place it through the Control API).
            //    The anchor is added from the connected build, so place it after the project appears on the screen (is registered)
            await cdp.WaitForAsync($"{ProgramFileRow} !== undefined", value => value == "True", ct);
            await AppControlApi.PutAsync(session.ObservationPort, GateRowPath, """{ "trace": { } }""", ct);

            // 2) Rows line up in Observation Sets in the lower area (a frame that is always shown). A row has 2 levels (note or statement text / place), and its height is twice the row height (18px)
            await cdp.WaitForAsync("document.querySelectorAll('[data-pane=ObservationSets] [data-config-kind=row]').length", value => value != "0", ct);
            Assert.Equal("36px", await cdp.EvaluateAsync("getComputedStyle(document.querySelector('[data-config-kind=row]')).height", ct));

            // 3) A rejection (Wait out of range) appears as a Notice bar at the top of the list
            await PutExpectingRejectionAsync(session.ObservationPort, GateRowPath, """{ "wait": { "ms": 0 } }""", ct);
            await cdp.WaitForAsync(
                "document.querySelector('[data-notice=observationConfigurationRejected]') !== null",
                value => value == "True",
                ct);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggee.DisposeAsync();
        }
    }

    /// <summary>Selects Program.cs in the Explorer, and returns the selector of the gutter slot on the line of the gate statement (the line number is read from the DOM, not from the Map).</summary>
    /// <remarks>
    /// Even when pressed while Code is being laid out again right after opening, the slot passes the number of the line it rendered, so this does not wait for the layout to finish.
    /// When the layout happens between press and release and the click does not reach the slot, <see cref="CdpClient.ClickAsync"/> presses again.
    /// </remarks>
    private static async Task<string> SelectProgramFileAndFindGutterAsync(CdpClient cdp, string glyph, CancellationToken ct)
    {
        await cdp.WaitForAsync($"{ProgramFileRow} !== undefined", value => value == "True", ct);
        await cdp.EvaluateAsync($"{ProgramFileRow}.click()", ct);
        await cdp.WaitForAsync($"document.querySelectorAll('[data-stmt-id=\"{GateStatementId}\"]').length", value => value != "0", ct);

        var line = await cdp.WaitForAsync(
            $"document.querySelector('[data-stmt-id=\"{GateStatementId}\"]').closest('.code-line').dataset.line",
            value => !string.IsNullOrEmpty(value),
            ct);

        return $"[data-line=\"{line}\"] [data-gutter=\"{glyph}\"]";
    }

    /// <summary>Sends a configuration operation expecting it to be rejected (AppControlApi treats anything but 2xx as a failure, so only this sends directly).</summary>
    private static async Task PutExpectingRejectionAsync(int port, string path, string json, CancellationToken ct)
    {
        using var http = await AccessTokenFile.CreateHttpClientAsync(port, ct);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await http.PutAsync(path, content, ct);
        // A rejection by the guards in front of the endpoint (such as 401) would also be "not a success", so also check that it is a rejection inside the endpoint (400).
        Assert.True(response.StatusCode == System.Net.HttpStatusCode.BadRequest, $"The out-of-range wait returned {(int)response.StatusCode}; the rejection band cannot appear.");
    }
}
