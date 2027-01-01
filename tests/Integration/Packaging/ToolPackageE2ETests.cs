using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;
using RealtimeDebugger.Tests.Integration.Support;

namespace RealtimeDebugger.Tests.Integration.Packaging;

/// <summary>
/// The debugger tool installed from its package (<c>dotnet tool install</c>) starts as <c>rtd</c>: the Control API answers, the UI page and its static files come from the package,
/// and it stops on <c>POST /api/shutdown</c>.
/// </summary>
/// <remarks>
/// The other tests start the debugger from the build output of this repository, so the package path (the publish output under tools\, the static web assets that the tool carries) is exercised only here.
/// </remarks>
[Collection(DotnetBuildingCollection.Name)]
[Trait("Category", "Integration")]
public sealed partial class ToolPackageE2ETests : IDisposable
{
    private readonly PackageUserRepository _repository = new("tool");

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task Tool_ShouldStartFromItsPackage_ServeTheControlApiAndTheUi_AndStopOnShutdown()
    {
        var ct = TestContext.Current.CancellationToken;
        var rtd = await _repository.InstallToolAsync();

        var startInfo = new ProcessStartInfo(rtd) { WorkingDirectory = _repository.Root };
        foreach (var argument in new[]
                 {
                     "--no-browser", "--port", TestPorts.ToolPackage.ToString(), "--ui-port", TestPorts.ToolPackageUi.ToString(), "--root", _repository.Root,
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        await using var debugger = LoggedProcess.Start("rtd", startInfo, _repository.LogPath("rtd"));

        // The file is written by this start (another process may have left one for the same port)
        var accessToken = await TestWait.UntilAsync(
            () => AccessTokenFile.TryRead(TestPorts.ToolPackage),
            file => file?.Pid == debugger.Process.Id,
            "the installed rtd wrote its access token file",
            ct);
        using var http = accessToken!.CreateHttpClient();

        var runs = await http.GetAsync("/api/runs", ct);
        Assert.Equal(HttpStatusCode.OK, runs.StatusCode);

        // The page and the stylesheets it links (static web assets of the UI library and of the host, carried in the package)
        using var browser = new HttpClient();
        var page = await browser.GetStringAsync(accessToken.UiUrlWithToken, ct);
        var stylesheets = StylesheetLink().Matches(page).Select(match => match.Groups["href"].Value).ToList();
        Assert.NotEmpty(stylesheets);
        foreach (var href in stylesheets)
        {
            var css = await browser.GetAsync(new Uri(new Uri(accessToken.UiUrl!), href), ct);
            Assert.True(css.StatusCode == HttpStatusCode.OK, $"{href} answered {css.StatusCode}");
        }

        var shutdown = await http.PostAsync("/api/shutdown", JsonContent.Create(new { }), ct);
        Assert.Equal(HttpStatusCode.Accepted, shutdown.StatusCode);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TestTimeouts.Condition);
        Assert.Equal(0, await debugger.WaitForExitAsync(timeout.Token));
    }

    [GeneratedRegex("""<link[^>]+rel="stylesheet"[^>]+href="(?<href>[^"]+\.css)""")]
    private static partial Regex StylesheetLink();
}
