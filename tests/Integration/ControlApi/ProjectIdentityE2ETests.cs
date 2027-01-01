using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using InspectResponseStatus = RealtimeDebugger.Observation.Public.Inspect.InspectResponseStatus;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>
/// The identity of Execution Facts is run × BuildId, and ProjectStableKey is the name they are called by for searching. Even when 1 run has 2 builds of the same Key (a plugin reloaded in 1 launch)
/// and a project without a key, the session storage location and the readers of the Control API do not mix up the facts. The test itself connects to a real host in the role of the debuggee.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ProjectIdentityE2ETests : IDisposable
{
    private const int ProcessId = 950001;
    private const string PluginKey = "src/Plugin";

    private static readonly Guid FirstPluginBuild = Guid.Parse("a1a1a1a1-0000-4000-8000-000000000001");
    private static readonly Guid SecondPluginBuild = Guid.Parse("a2a2a2a2-0000-4000-8000-000000000002");
    private static readonly Guid UnkeyedBuild = Guid.Parse("a3a3a3a3-0000-4000-8000-000000000003");

    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-project-identity-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Repository => Path.Combine(_root, "repo");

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
    public async Task SessionAndControlApi_ShouldKeepEveryBuildApart_WhenOneRunHasTwoBuildsOfAKeyAndAnUnkeyedProject()
    {
        var ct = TestContext.Current.CancellationToken;
        var runId = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(Repository, ".rtd", "config"));
        await using var host = new DebuggerHost(new DebuggerHostOptions { Port = TestPorts.ProjectIdentity, RtdRootPath = Repository });
        await host.StartAsync(ct);
        await using var debuggee = new WebSocketMessageBroker(new ProtobufEnvelopeCodec());
        await debuggee.StartAsync(TestPorts.WebSocketUrl(TestPorts.ProjectIdentity), ct);
        await debuggee.EnqueueAsync(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "ProjectIdentityTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = runId,
            },
            ct);

        // Register 2 builds of the same Key (a reload), and a project outside `.rtd/` (no key).
        await RegisterProjectAsync(debuggee, host, FirstPluginBuild, PluginKey, "Plugin", ct);
        await RegisterProjectAsync(debuggee, host, SecondPluginBuild, PluginKey, "Plugin", ct);
        await RegisterProjectAsync(debuggee, host, UnkeyedBuild, string.Empty, "Vendor", ct);
        await debuggee.EnqueueAsync(
            new ObservationTickMessage
            {
                TickSeq = 1,
                TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ExecutionActivitySnapshots =
                {
                    new ProjectExecutionActivitySnapshot { BuildIdGuid = FirstPluginBuild, ExecutedBits = { 1 } },
                    new ProjectExecutionActivitySnapshot { BuildIdGuid = SecondPluginBuild, ExecutedBits = { 1 } },
                    new ProjectExecutionActivitySnapshot { BuildIdGuid = UnkeyedBuild, ExecutedBits = { 1 } },
                },
            },
            ct);
        var process = await TestWait.UntilAsync(
            () => host.GetProcess(runId),
            candidate => candidate?.Projects.Values.All(project => project.CaptureFlightRecorderHistory().Diffs.Count > 0) == true,
            "tick 1 recorded for every build",
            ct);

        // session: the storage location is separate per identity (different folders even for the same Key), and a project without a key can be written too.
        var runDirectory = Path.Combine(Repository, ".rtd", "session", "runs", RunDirectoryName(process!.RunStartedAt, runId));
        foreach (var relative in new[]
        {
            Path.Combine("projects", "src", "Plugin", FirstPluginBuild.ToString("D")),
            Path.Combine("projects", "src", "Plugin", SecondPluginBuild.ToString("D")),
            Path.Combine("projects", "_unkeyed", UnkeyedBuild.ToString("D")),
        })
        {
            var activityFile = Path.Combine(runDirectory, relative, "execution-activity.jsonl");
            await TestWait.UntilAsync(() => File.Exists(activityFile), $"execution activity written to {relative}", ct);
        }

        // The project list in run-info is the index of the storage locations (a project without a key has no Key field).
        var runInfo = await TestWait.UntilAsync(
            () => ReadJsonOrNull(Path.Combine(runDirectory, "run-info.json")),
            info => info?.RootElement.GetProperty("projects").GetArrayLength() == 3,
            "run-info lists the three builds",
            ct);
        var unkeyedEntry = Assert.Single(runInfo!.RootElement.GetProperty("projects").EnumerateArray(), entry => entry.GetProperty("buildId").GetGuid() == UnkeyedBuild);
        Assert.False(unkeyedEntry.TryGetProperty("project", out _));
        Assert.Equal($"projects/_unkeyed/{UnkeyedBuild:D}", unkeyedEntry.GetProperty("directory").GetString());

        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.ProjectIdentity, ct);

        // /api/runs also lists projects without a key (the name and BuildId always, the Key only when there is one).
        var runs = await ReadAsync<RunListResponse>(await http.GetAsync("/api/runs", ct), ct);
        var run = Assert.Single(runs.Runs, candidate => candidate.RunId == runId);
        Assert.Equal(
            [(FirstPluginBuild, PluginKey), (SecondPluginBuild, PluginKey), (UnkeyedBuild, null)],
            run.Projects.Select(project => (project.BuildId, project.ProjectStableKey)).OrderBy(project => project.BuildId));
        Assert.Equal("Vendor", Assert.Single(run.Projects, project => project.BuildId == UnkeyedBuild).Name);

        // If 2 builds match the Key, it does not choose and returns the candidates with 409.
        var ambiguous = await http.GetAsync($"/api/runs/{runId}/projects/{Uri.EscapeDataString(PluginKey)}/records?from=1&to=1", ct);
        Assert.Equal(HttpStatusCode.Conflict, ambiguous.StatusCode);
        Assert.Equal(
            [FirstPluginBuild, SecondPluginBuild],
            (await ReadAsync<ProjectAmbiguousResponse>(ambiguous, ct)).CandidateBuildIds.Order());

        // With a BuildId, both builds and the project without a key can be read. The response returns the identity (BuildId) and the name it is called by (Key).
        foreach (var (buildId, key) in new[] { (SecondPluginBuild, (string?)PluginKey), (UnkeyedBuild, null) })
        {
            var records = await http.GetAsync($"/api/runs/{runId}/projects/{buildId}/records?from=1&to=1", ct);
            Assert.Equal(HttpStatusCode.OK, records.StatusCode);
            var body = await ReadAsync<LiveRecordsResponse>(records, ct);
            Assert.Equal((runId, buildId, key), (body.RunId, body.BuildId, body.ProjectStableKey));
            Assert.Equal(1ul, Assert.Single(body.Activity.Records).TickSeq);
        }

        // Inspect resolves the same way: the Key gets 409, and a BuildId not in this run gets 404.
        var inspectAmbiguous = await http.PostAsJsonAsync("/api/inspect", new InspectCommandRequest(runId, PluginKey, 0, "x"), ControlApiJson.Options, ct);
        Assert.Equal(HttpStatusCode.Conflict, inspectAmbiguous.StatusCode);
        var inspectMissing = await http.PostAsJsonAsync("/api/inspect", new InspectCommandRequest(runId, Guid.NewGuid().ToString(), 0, "x"), ControlApiJson.Options, ct);
        Assert.Equal(HttpStatusCode.NotFound, inspectMissing.StatusCode);
        Assert.Equal(InspectResponseStatus.ProjectNotFound, (await ReadAsync<InspectResponse>(inspectMissing, ct)).Status);

        // A number in extent out of range gets 400 (rejected before the project is resolved, and not sent to the debuggee).
        var inspectBadExtent = await http.PostAsync(
            "/api/inspect",
            new StringContent($$"""{"runId":"{{runId}}","project":"{{UnkeyedBuild}}","statementId":0,"expression":"x","extent":{"depth":4} }""", System.Text.Encoding.UTF8, "application/json"),
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, inspectBadExtent.StatusCode);

        // The same for steps (the Step Limit): 400 when out of range.
        foreach (var steps in new[] { 0, 1_000_001 })
        {
            var inspectBadSteps = await http.PostAsync(
                "/api/inspect",
                new StringContent($$"""{"runId":"{{runId}}","project":"{{UnkeyedBuild}}","statementId":0,"expression":"x","steps":{{steps}} }""", System.Text.Encoding.UTF8, "application/json"),
                ct);
            Assert.Equal(HttpStatusCode.BadRequest, inspectBadSteps.StatusCode);
        }
    }

    private async Task RegisterProjectAsync(WebSocketMessageBroker debuggee, DebuggerHost host, Guid buildId, string projectStableKey, string projectName, CancellationToken ct)
    {
        await debuggee.EnqueueAsync(ProjectRegistrationMessages.From(CreateMap(buildId, projectStableKey, projectName)), ct);
        await TestWait.UntilAsync(
            () => host.GetProcesses().FirstOrDefault(process => process.ProcessId == ProcessId)?.GetProject(buildId) != null,
            $"project {projectName} ({buildId}) registered",
            ct);
    }

    private ProjectInstrumentationMap CreateMap(Guid buildId, string projectStableKey, string projectName)
    {
        const string Source = "class Order { }";

        // A project without a key is placed outside `.rtd/` (outside the repository).
        var projectDirectory = projectStableKey.Length == 0
            ? Path.Combine(_root, "outside", projectName)
            : Path.Combine([Repository, .. projectStableKey.Split('/')]);
        Directory.CreateDirectory(Path.Combine(projectDirectory, "Checkout"));
        File.WriteAllText(Path.Combine(projectDirectory, "Checkout", "Order.cs"), Source);

        return InstrumentationMapFactory.Map(
            buildId: buildId,
            projectStableKey: projectStableKey,
            projectName: projectName,
            projectAbsolutePath: projectDirectory,
            files:
            [
                InstrumentationMapFactory.File(
                    "Checkout\\Order.cs",
                    [InstrumentationMapFactory.Method("Order.Place")],
                    SourceContentHash.Compute(Encoding.UTF8.GetBytes(Source))),
            ],
            statements: [InstrumentationMapFactory.Statement(fileId: 0, methodId: 0)]);
    }

    // The form of the run folder name is the same as the product's SessionFileLayout (`yyyyMMddTHHmmssZ_` + the first 8 characters of the RunId in "N" format).
    private static string RunDirectoryName(DateTimeOffset runStartedAt, Guid runId)
        => runStartedAt.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture) + "_" + runId.ToString("N")[..8];

    private static JsonDocument? ReadJsonOrNull(string path)
    {
        try
        {
            return File.Exists(path) ? JsonDocument.Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            // In the middle of a rewrite, read again next time.
            return null;
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
        where T : class
        => await response.Content.ReadFromJsonAsync<T>(ControlApiJson.Options, ct)
           ?? throw new InvalidDataException($"Control API returned an empty {typeof(T).Name} body.");
}
