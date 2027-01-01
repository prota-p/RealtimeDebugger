using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;
using System.Net;
using System.Net.Http.Json;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Integration.Support.ControlApiResponses;

namespace RealtimeDebugger.Tests.Integration.Recording;

/// <summary>
/// The list of saved Recordings is one fact of the debugger: whichever entrance changes it (the Control API, or a window of the UI), every window's list follows
/// without that window asking for a reread.
/// </summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class UiRecordingsListSharedTests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-recordings-shared-" + Guid.NewGuid().ToString("N"))).FullName;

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
    public async Task FreezeAndDelete_ShouldReachEveryWindow_WhicheverEntranceMadeThem()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        context.Services.AddRealtimeDebugger(options =>
        {
            options.Port = TestPorts.DebuggerServer;
            options.RtdRootPath = _root;
        });
        context.Services.AddDebuggerUi();

        var debuggerHost = context.Services.GetRequiredService<DebuggerHost>();
        context.Services.ActivateDebuggerUi();
        await debuggerHost.StartAsync(ct);

        try
        {
            await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            var store = context.Services.GetRequiredService<IObservationState>();
            using var otherWindow = context.Services.CreateScope();
            var otherStore = otherWindow.ServiceProvider.GetRequiredService<IObservationState>();
            var requests = context.Services.GetRequiredService<IDebuggerRequests>();
            await TestWait.UntilAsync(
                () => store.Runs.Any(run => run.ProcessId == debuggee.ProcessId), "run appeared in the store", ct);

            // The list is read at startup, without a window asking (an empty list then means "none", not "not read yet").
            await TestWait.UntilAsync(() => store.HasListedRecordings && otherStore.HasListedRecordings, "the list was read at startup", ct);
            Assert.Empty(store.Recordings);

            // 1) Freeze through the Control API (the entrance of AI): both windows get the Recording, and neither asked for a reread.
            using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.DebuggerServer, ct);
            var freezeHttpResponse = await http.PostAsJsonAsync("/api/freeze", new FreezeCommandRequest("from the control api"), ControlApiJson.Options, ct);
            Assert.Equal(HttpStatusCode.OK, freezeHttpResponse.StatusCode);
            var savedByApi = (await ReadRequiredAsync<FreezeCommandResponse>(freezeHttpResponse, ct)).RecordingId!;
            await TestWait.UntilAsync(
                () => Has(store, savedByApi) && Has(otherStore, savedByApi), "the Recording saved through the Control API reached both windows", ct);

            // 2) Freeze from a window of the UI: the other window gets it too.
            var frozen = await requests.FreezeAsync("from a window", ct);
            Assert.NotNull(frozen);
            var savedByWindow = frozen.Summary.RecordingId;
            Assert.NotEqual(savedByApi, savedByWindow);
            await TestWait.UntilAsync(
                () => Has(store, savedByWindow) && Has(otherStore, savedByWindow), "the Recording saved from a window reached both windows", ct);

            // 3) Delete from one window: it leaves the other window's list too. One that is not there changes nothing.
            Assert.Equal(RecordingDeleteResult.Deleted, await otherStore.DeleteRecordingAsync(savedByApi, ct));
            await TestWait.UntilAsync(
                () => !Has(store, savedByApi) && !Has(otherStore, savedByApi), "the deleted Recording left both windows", ct);
            Assert.Equal(RecordingDeleteResult.NotFound, await store.DeleteRecordingAsync(savedByApi, ct));
            Assert.True(Has(store, savedByWindow) && Has(otherStore, savedByWindow));
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }

    private static bool Has(IObservationState store, string recordingId) =>
        store.Recordings.Any(recording => recording.RecordingId == recordingId);
}
