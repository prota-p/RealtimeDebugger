using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;
using System.Net;
using System.Net.Http.Json;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Tests.Integration.Support;
using static RealtimeDebugger.Tests.Integration.Support.ControlApiResponses;

namespace RealtimeDebugger.Tests.Integration.Screenshots;

/// <summary>
/// The HTTP surface of `Screenshot`: read the window list → write an entry → read it back → remove it (the closed loop of an AI).
/// Needs no debuggee (the debugger itself realizes it, and the intent can be placed even without a run), so it runs alone on a dedicated port.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ScreenshotControlApiE2ETests : IDisposable
{
    private const string ProjectStableKey = "tests/Debuggees/WorkloadApp";

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-screenshot-api-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A failure to clean up the temporary directory does not affect the test result.
        }
    }

    [Fact]
    public async Task ControlApi_ShouldRoundTripScreenshotEntries_AndExposeTheWindowList()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.ScreenshotControlApi,
            RtdRootPath = _root,
        });
        await host.StartAsync(ct);

        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ScreenshotControlApi, ct);
        // `Screenshot` is outside the sets, 1 per project. The project key in the URL fits in 1 segment with `%2F`.
        var screenshotPath = "/api/config/observation/screenshots/" + Uri.EscapeDataString(ProjectStableKey);

        // 1) The window list (the same endpoint that the UI input field reads). It is empty on a host without a capture port, and the endpoint itself is alive
        var windowsResponse = await http.GetAsync("/api/windows", ct);
        Assert.Equal(HttpStatusCode.OK, windowsResponse.StatusCode);
        Assert.Empty((await ReadRequiredAsync<WindowListResponse>(windowsResponse, ct)).Windows);

        // 2) Write an entry. There is no round trip to a debuggee, so it is accepted with the Binding Reports empty
        var putResponse = await http.PutAsJsonAsync(
            screenshotPath,
            new ScreenshotDocument("window", new WindowSelectorDocument("WorkloadApp", "WindowsTerminal"), "the terminal window"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.OK, putResponse.StatusCode);
        var put = await ReadRequiredAsync<ObservationConfigurationAcceptance>(putResponse, ct);
        Assert.True(put.IsAccepted);
        Assert.Equal(1, put.Revision);
        Assert.DoesNotContain(put.BindingReports, report => report.ObservationConfigurationKind == ObservationConfigurationKind.Screenshot);

        // 3) Read it back (the JSON spelling is the same as screenshots.json; project is the key)
        var configuration = await ReadRequiredAsync<ObservationConfigurationResponse>(await http.GetAsync("/api/config/observation", ct), ct);
        var (project, screenshot) = Assert.Single(configuration.Screenshots);
        Assert.Equal((ProjectStableKey, "window", "WorkloadApp", "WindowsTerminal", "the terminal window"),
            (project, screenshot.Target, screenshot.Window!.TitleContains, screenshot.Window.ProcessName, screenshot.Note));
        var screenshotsFile = Path.Combine(_root, ".rtd", "config", "observation", "screenshots.json");
        await TestWait.UntilAsync(() => File.Exists(screenshotsFile), "screenshots.json written", ct);

        // 4) Mapping of rejections: wrong spelling = 400 (error body), inconsistency between the target and the selector = 400 (Acceptance Result), missing entry = 404
        var unknownTargetResponse = await http.PutAsJsonAsync(
            screenshotPath,
            new ScreenshotDocument("monitor"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknownTargetResponse.StatusCode);
        Assert.Contains("must be one of", (await ReadRequiredAsync<ControlApiErrorResponse>(unknownTargetResponse, ct)).Error);

        // An unknown field (project of the previous form, a misspelling) is not skipped but gets 400, and its location is returned.
        var unknownFieldResponse = await http.PutAsync(
            screenshotPath,
            new StringContent("""{ "project": "src/App", "target": "desktop" }""", System.Text.Encoding.UTF8, "application/json"),
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknownFieldResponse.StatusCode);
        Assert.Contains("$.project", (await ReadRequiredAsync<ControlApiErrorResponse>(unknownFieldResponse, ct)).Error);

        var selectorOnProcessResponse = await http.PutAsJsonAsync(
            screenshotPath,
            new ScreenshotDocument("process", new WindowSelectorDocument("WorkloadApp")),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, selectorOnProcessResponse.StatusCode);
        var rejected = await ReadRequiredAsync<ObservationConfigurationAcceptance>(selectorOnProcessResponse, ct);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidScreenshotTarget, Assert.Single(rejected.ValidationErrors).Kind);
        Assert.Equal(1, rejected.Revision);

        var missingResponse = await http.DeleteAsync("/api/config/observation/screenshots/" + Uri.EscapeDataString("src/NoSuchProject"), ct);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
        Assert.Equal(ObservationConfigurationValidationErrorKind.EntryNotFound, Assert.Single((await ReadRequiredAsync<ObservationConfigurationAcceptance>(missingResponse, ct)).ValidationErrors).Kind);

        // 5) Remove: when the current set is `default` and there is no `Screenshot` either, the file of the configuration outside the sets also disappears
        var deleteResponse = await http.DeleteAsync(screenshotPath, ct);
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        Assert.Equal(2, (await ReadRequiredAsync<ObservationConfigurationAcceptance>(deleteResponse, ct)).Revision);
        var afterDelete = await ReadRequiredAsync<ObservationConfigurationResponse>(await http.GetAsync("/api/config/observation", ct), ct);
        Assert.Empty(afterDelete.Screenshots);
        await TestWait.UntilAsync(() => !File.Exists(screenshotsFile), "screenshots.json removed", ct);
    }
}
