using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Integration.Registration;

/// <summary>
/// Pins the subscription wiring of the Observation State Store through a real <see cref="DebuggerHost"/>.
/// </summary>
/// <remarks>
/// The unit tests (<c>ObservationRunStoreTests</c>) own the update rules themselves. This checks
/// only the wiring, "which event of the host is passed to the rules with which values", which is the range unit tests cannot reach.
/// The test itself plays the debuggee with the broker, so it decides when the disconnect and the re-registration happen.
/// </remarks>
[Trait("Category", "Integration")]
public sealed class ObservationStateStoreIntegrationTests
{
    private const int ProcessId = 910006;

    /// <summary>
    /// The wiring. Runs the path that corresponds, on a real machine, to "the run name does not become empty even when the debuggee is restarted,
    /// and the terminated display matches the actual state".
    /// </summary>
    [Fact]
    public async Task Store_ShouldKeepRunNamed_AndFollowTerminationAndReconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();

        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ObservationStateStore });
        await host.StartAsync(ct);
        using var store = new SharedObservationState(host, NullLogger<SharedObservationState>.Instance);

        await using (var firstSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec()))
        {
            await ConnectAndRegisterAsync(firstSession, runId, ct);

            // The registration is the only source of the Run Summary metadata. The display name does not remain empty.
            await TestWait.UntilAsync(
                () => store.FindRun(runId)?.DisplayName,
                displayName => displayName == "IntegrationDebuggee",
                "run named from the registration",
                ct);
        }

        // The disconnect notification names the run. That run, not the pid, is treated as terminated.
        await TestWait.UntilAsync(
            () => store.FindRun(runId) is { IsRunning: false },
            "run marked terminated after disconnect",
            ct);

        await using var secondSession = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await ConnectAndRegisterAsync(secondSession, runId, ct);

        // A reconnect after a brief disconnect names the same run id again. Terminated → returned can happen as a fact, so the display also returns.
        await TestWait.UntilAsync(
            () => store.FindRun(runId) is { IsRunning: true, DisplayName: "IntegrationDebuggee" },
            "run returned to running after reconnecting with the same run id",
            ct);
    }

    /// <summary>
    /// The wiring of the intent snapshot: initially synchronized through the reader at construction (the intent settled before the subscription), and replaced by ObservationConfigurationChanged after that.
    /// </summary>
    [Fact]
    public async Task Store_ShouldMirrorObservationConfiguration_FromInitialSyncAndChanges()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ObservationStateStore });
        await host.StartAsync(ct);
        // There is no connected build, so the row is placed with its anchor.
        var before = await host.PutObservationSetAsync(ObservationConfigurationTestData.Set("before", ObservationConfigurationTestData.Row("src/App", 0)), ct);
        Assert.True(before.IsAccepted);

        using var store = new SharedObservationState(host, NullLogger<SharedObservationState>.Instance);

        // The intent from before the subscription is copied by the initial synchronization of the reader.
        Assert.Equal(before.Revision, store.ObservationConfiguration.Snapshot.Revision);
        Assert.Equal(0, store.ObservationConfiguration.Snapshot.Accepted.Sets["before"].Rows.Single().StatementId);
        Assert.False(store.ObservationConfiguration.Persistence.IsEnabled);

        var changes = new List<ObservationChange>();
        store.Changed += changes.Add;
        var after = await host.PutObservationSetRowAsync(ObservationSet.DefaultId, ObservationConfigurationTestData.WaitRow("src/App", 1, Timeout.InfiniteTimeSpan), ct);
        Assert.True(after.IsAccepted);

        await TestWait.UntilAsync(
            () => store.ObservationConfiguration.Snapshot.Revision,
            revision => revision == after.Revision,
            "ObservationConfigurationChanged reached the store",
            ct);
        Assert.Equal(Timeout.InfiniteTimeSpan, store.ObservationConfiguration.Snapshot.Accepted.Sets[ObservationSet.DefaultId].Rows.Single().Wait);
        Assert.Contains(changes, change => change.Kind == ObservationChangeKind.ObservationConfigurationChanged);
    }

    /// <summary>
    /// The wiring of the copy of Notices: initially synchronized through the reader at construction (rejections before the subscription), and replaced by NoticeReported after that.
    /// The rejection of an AI's request (HTTP) also appears in the UI's copy, and points at the same Sequence as `GET /api/notices` (the UI and the AI read the same facts).
    /// </summary>
    [Fact]
    public async Task Store_ShouldMirrorNotices_FromInitialSyncAndEvents_AndAgreeWithControlApi()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ObservationStateStore });
        await host.StartAsync(ct);
        var before = await host.PutObservationSetAsync(ObservationConfigurationTestData.Set("zero-wait", ObservationConfigurationTestData.WaitRow("src/App", 0, TimeSpan.Zero)), ct);
        Assert.False(before.IsAccepted);

        using var store = new SharedObservationState(host, NullLogger<SharedObservationState>.Instance);

        // The rejection from before the subscription is copied by the initial synchronization of the reader.
        var initial = Assert.Single(store.Notices);
        Assert.Equal((NoticeKind.ObservationConfigurationRejected, "zero-wait", before.Revision), (initial.Kind, initial.EntryId, initial.Revision));

        var changes = new List<ObservationChange>();
        store.Changed += changes.Add;

        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ObservationStateStore, ct);
        var rejected = await http.PutAsJsonAsync(
            "/api/config/observation/sets/from-ai",
            new ObservationSetDocument(Rows:
            [
                new ObservationSetRowDocument("src/App", 0, Wait: new WaitDocument(JsonSerializer.SerializeToElement(0)), Anchor: new StatementAnchorDocument("Any.cs", "Any.Method()", "statement();", 0)),
            ]),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        await TestWait.UntilAsync(
            () => store.Notices.Any(notice => notice.EntryId == "from-ai"),
            "NoticeReported reached the store",
            ct);
        Assert.Contains(changes, change => change.Kind == ObservationChangeKind.NoticeReported);

        using var listed = await http.GetAsync("/api/notices?after=" + initial.Sequence, ct);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var response = await listed.Content.ReadFromJsonAsync<NoticeListResponse>(ControlApiJson.Options, ct);
        Assert.NotNull(response);
        var fromApi = Assert.Single(response.Notices);
        var fromStore = Assert.Single(store.Notices, notice => notice.EntryId == "from-ai");
        Assert.Equal((fromStore.Sequence, fromStore.Kind, fromStore.Revision, fromStore.Detail), (fromApi.Sequence, fromApi.Kind, fromApi.Revision, fromApi.Detail));
    }

    /// <summary>
    /// The wiring of a persistence failure: the write runs asynchronously, debounced after a change, so the failure arrives later through ObservationConfigurationPersistenceStateChanged.
    /// Makes `.rtd/config` a file so that the output directory cannot be created.
    /// </summary>
    [Fact]
    public async Task Store_ShouldMirrorPersistenceFailure_WhenSnapshotFileCannotBeWritten()
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-store-persistence-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, ".rtd"));
            await File.WriteAllTextAsync(Path.Combine(root, ".rtd", "config"), "not a directory", ct);

            await using var host = new DebuggerHost(new DebuggerHostOptions
            {
                Port = TestPorts.ObservationStateStore,
                RtdRootPath = root,
                ObservationConfigurationWriteDebounce = TimeSpan.FromMilliseconds(50),
            });
            await host.StartAsync(ct);
            using var store = new SharedObservationState(host, NullLogger<SharedObservationState>.Instance);
            Assert.True(store.ObservationConfiguration.Persistence.IsEnabled);
            Assert.Null(store.ObservationConfiguration.Persistence.LastFailure);

            Assert.True((await host.PutObservationSetRowAsync(ObservationSet.DefaultId, ObservationConfigurationTestData.Row("src/App", 0), ct)).IsAccepted);

            await TestWait.UntilAsync(
                () => store.ObservationConfiguration.Persistence.LastFailure?.Kind,
                kind => kind == ObservationConfigurationPersistenceFailureKind.Save,
                "save failure reached the store",
                ct);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // A failure to clean up the temporary directory does not affect the test result.
            }
        }
    }

    private static async Task ConnectAndRegisterAsync(
        WebSocketMessageBroker debuggeeSession,
        Guid runId,
        CancellationToken ct)
    {
        await debuggeeSession.StartAsync(TestPorts.WebSocketUrl(TestPorts.ObservationStateStore), ct);
        await debuggeeSession.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "IntegrationDebuggee.exe",
                RunStartedUnixMs = DateTimeOffset.UnixEpoch.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                EntryAssemblyName = "IntegrationDebuggee",
                RunIdGuid = runId
            },
            ct);
    }
}
