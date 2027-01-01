using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Observation.Public.FocusLinks;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Integration.Support;
using static RealtimeDebugger.Tests.Integration.Support.ControlApiResponses;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>Verifies with a real debuggee that runs → reading and writing the configuration → Inspect → Freeze on the same Kestrel go through the HTTP/JSON boundary.</summary>
[Collection(DebuggeeIntegrationCollections.B)]
[Trait("Category", "Integration")]
public sealed class ControlApiE2ETests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-control-api-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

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

    /// <summary>
    /// GET endpoints do not change the configuration (an <c>&lt;img&gt;</c> of another site's page can send a GET without Origin). Runs every GET into its endpoint with the arguments of a real run
    /// and the needed query (checks for 200), and compares <c>GET /api/config/observation</c> before and after. Checks only the configuration (the debuggee advances the observation records).
    /// </summary>
    [Fact]
    [Trait("Threat", "api-cross-site")]
    [Trait("Spec", "Spec.ObservationConfiguration.SystemNeverChangesIntent")]
    public async Task GetEndpoints_ShouldNotChangeObservationConfiguration_WithLiveRun()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.DebuggerServer,
            RtdRootPath = _root,
        });
        await host.StartAsync(ct);

        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (observedProcess, observedProject, payloadTraceHit) =
            await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(host, handle, callback);
        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.DebuggerServer, ct);
        var tick = payloadTraceHit.TickSeq;
        // The query needed inside the endpoint. Adding a GET endpoint whose query is missing here fails with 400, so add it here.
        var queries = new Dictionary<string, string>
        {
            ["records"] = $"?from={tick}&to={tick}",
            ["snapshot"] = $"?tick={tick}",
            ["statements"] = "?method=Main",
        };
        string Argument(string name) => name switch
        {
            "runId" => observedProcess.RunId.ToString(),
            "projectStableKey" or "project" => Uri.EscapeDataString(observedProject.ProjectStableKey),
            "statementId" => payloadTraceHit.StatementId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"No live value for route parameter '{name}'."),
        };
        var getPaths = ControlApiEndpointCatalog.Enumerate()
            .Where(endpoint => endpoint.Method == "GET")
            .Select(endpoint => ControlApiEndpointCatalog.Fill(endpoint.Pattern, Argument))
            .Select(path => path + queries.GetValueOrDefault(path[(path.LastIndexOf('/') + 1)..], ""))
            .ToArray();
        Assert.Contains(getPaths, path => path.Contains("/statements/", StringComparison.Ordinal));

        var before = await ReadIntentAsync(http, ct);
        foreach (var path in getPaths)
        {
            using var response = await http.GetAsync(path, ct);

            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} returned {(int)response.StatusCode}.");
        }

        Assert.Equal(before, await ReadIntentAsync(http, ct));
    }

    // Only the intent of the configuration and the revision (the binding and compile results arrive late from the debuggee, so they are not compared).
    private static async Task<string> ReadIntentAsync(HttpClient http, CancellationToken ct)
    {
        using var json = JsonDocument.Parse(await http.GetStringAsync("/api/config/observation", ct));
        return json.RootElement.GetProperty("revision").GetRawText() + json.RootElement.GetProperty("sets").GetRawText();
    }

    [Fact]
    public async Task ControlApi_ShouldRunInspectAndFreeze_ForRunSelectedFromRuns()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.DebuggerServer,
            RtdRootPath = _root,
            UiUrl = "http://localhost:5100/",
        });
        await host.StartAsync(ct);

        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (observedProcess, observedProject, payloadTraceHit) =
            await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(host, handle, callback);

        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.DebuggerServer, ct);

        var runsHttpResponse = await http.GetAsync("/api/runs", ct);
        Assert.Equal(HttpStatusCode.OK, runsHttpResponse.StatusCode);
        var runsResponse = await ReadRequiredAsync<RunListResponse>(runsHttpResponse, ct);
        var run = Assert.Single(runsResponse.Runs, candidate => candidate.RunId == observedProcess.RunId);
        Assert.Equal(observedProcess.ProcessId, run.ProcessId);
        Assert.Equal(observedProcess.ProcessName, run.ProcessName);
        var project = Assert.Single(run.Projects, candidate => candidate.ProjectStableKey == observedProject.ProjectStableKey);
        Assert.Equal(observedProject.BuildId, project.BuildId);

        var livePath = $"/api/runs/{run.RunId}/projects/{Uri.EscapeDataString(project.ProjectStableKey)}";
        var recordsHttpResponse = await http.GetAsync(
            $"{livePath}/records?from={payloadTraceHit.TickSeq}&to={payloadTraceHit.TickSeq}",
            ct);
        Assert.Equal(HttpStatusCode.OK, recordsHttpResponse.StatusCode);
        var recordsResponse = await ReadRequiredAsync<LiveRecordsResponse>(recordsHttpResponse, ct);
        Assert.Equal((run.RunId, project.ProjectStableKey), (recordsResponse.RunId, recordsResponse.ProjectStableKey));
        Assert.False(recordsResponse.Activity.IsHeadTruncated);
        Assert.False(recordsResponse.Activity.IsTailPending);
        Assert.False(recordsResponse.Trace.IsHeadTruncated);
        Assert.False(recordsResponse.Trace.IsTailPending);

        var activityRecord = Assert.Single(recordsResponse.Activity.Records);
        Assert.Equal(payloadTraceHit.TickSeq, activityRecord.TickSeq);
        Assert.True(IsStatementExecuted(activityRecord.ExecutedBitWords, payloadTraceHit.StatementId));
        var traceRecord = Assert.Single(recordsResponse.Trace.Records);
        Assert.Equal(payloadTraceHit.TickSeq, traceRecord.TickSeq);
        var livePayloadHit = Assert.Single(traceRecord.Events.OfType<TraceHitEntry>(), hit =>
            hit.StatementId == payloadTraceHit.StatementId && hit.ThreadId == payloadTraceHit.ThreadId);
        Assert.Equal(payloadTraceHit.BuildId, livePayloadHit.BuildId);
        Assert.Contains(livePayloadHit.Locals, variable => variable.Name == "payload");

        var snapshotHttpResponse = await http.GetAsync($"{livePath}/snapshot?tick={payloadTraceHit.TickSeq}", ct);
        Assert.Equal(HttpStatusCode.OK, snapshotHttpResponse.StatusCode);
        var snapshotResponse = await ReadRequiredAsync<LiveSnapshotResponse>(snapshotHttpResponse, ct);
        Assert.False(snapshotResponse.IsBeforeRetainedWindow);
        Assert.False(snapshotResponse.IsTailPending);
        Assert.NotNull(snapshotResponse.Snapshot);
        var snapshot = snapshotResponse.Snapshot;
        Assert.Equal(payloadTraceHit.TickSeq, snapshot.TickSeq);
        Assert.Equal(payloadTraceHit.TickSeq, snapshot.Activity?.TickSeq);
        Assert.Equal(payloadTraceHit.TickSeq, snapshot.Trace?.TickSeq);
        var statement = snapshot.Statements[payloadTraceHit.StatementId];
        Assert.Equal(payloadTraceHit.StatementId, statement.StatementId);
        Assert.Equal(payloadTraceHit.TickSeq, statement.LastHitTickSeq);
        Assert.Equal(Observation.Domain.Models.FlightRecorder.LatestTraceStatus.Recorded, statement.LatestTraceStatus);
        Assert.NotNull(statement.LatestTrace);
        Assert.Equal(payloadTraceHit.TickSeq, statement.LatestTrace.TickSeq);
        Assert.All(snapshot.Statements.Select(entry => entry.LatestTrace?.Hit.ExecutionNodeId ?? 0).Where(id => id > 0).Append(snapshot.ExecutionNodes[0].NodeId), id => Assert.Contains(snapshot.ExecutionNodes, node => node.NodeId == id)); // The node list of the snapshot is looked up from the hits of the Latest Recorded Values

        // Statement lookup: look up again the statement that recorded payload, from its file and line, and read the most recent facts in 1 call.
        var map = Assert.IsType<RealtimeDebugger.Protocol.InstrumentationMap.ProjectInstrumentationMap>(observedProject.InstrumentationMap);
        var payloadStatement = map.StatementMappings[payloadTraceHit.StatementId];
        var payloadFile = map.FileMappings[payloadStatement.FileId].FileRelativePath;
        var statementsHttpResponse = await http.GetAsync(
            $"{livePath}/statements?file={Uri.EscapeDataString(payloadFile)}&line={payloadStatement.Span.StartLine}",
            ct);
        Assert.Equal(HttpStatusCode.OK, statementsHttpResponse.StatusCode);
        var statementsResponse = await ReadRequiredAsync<StatementListResponse>(statementsHttpResponse, ct);
        Assert.Equal(project.BuildId, statementsResponse.BuildId);
        var located = Assert.Single(statementsResponse.Statements, candidate => candidate.StatementId == payloadTraceHit.StatementId);
        Assert.Equal(payloadFile.Replace('\\', '/'), located.File);
        Assert.Contains(located.Locals, variable => variable.Name == "payload");
        // The Focus Link to hand to a person: the Focus of the statement (live) is on the base URL of the UI. file is given as a relative path (it reaches the file even when opened after a rebuild).
        Assert.NotNull(located.FocusLink);
        Assert.StartsWith("http://localhost:5100/?", located.FocusLink);
        Assert.Equal(
            new FocusLink(null, run.RunId, project.BuildId, payloadStatement.MethodId < 0 ? null : payloadStatement.MethodId, payloadTraceHit.StatementId, null) { ProjectStableKey = project.ProjectStableKey, FileRelativePath = located.File },
            FocusLink.Parse(located.FocusLink));

        var latestHttpResponse = await http.GetAsync($"{livePath}/statements/{payloadTraceHit.StatementId}", ct);
        Assert.Equal(HttpStatusCode.OK, latestHttpResponse.StatusCode);
        var latestResponse = await ReadRequiredAsync<StatementLatestResponse>(latestHttpResponse, ct);
        Assert.Equal(payloadTraceHit.StatementId, latestResponse.Statement.StatementId);
        Assert.Equal(located.FocusLink, latestResponse.Statement.FocusLink);
        Assert.True(latestResponse.LatestObservedTickSeq >= payloadTraceHit.TickSeq);
        Assert.True(latestResponse.Observation.LastHitTickSeq >= payloadTraceHit.TickSeq);
        Assert.NotNull(latestResponse.Observation.LatestTrace);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"{livePath}/statements", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"{livePath}/statements?file=Program.cs&line=0", ct)).StatusCode);
        var rangeHttpResponse = await http.GetAsync(
            $"{livePath}/statements?file={Uri.EscapeDataString(payloadFile)}&line={Math.Max(1, payloadStatement.Span.StartLine - 1)}-{payloadStatement.Span.EndLine + 1}",
            ct);
        var rangeResponse = await ReadRequiredAsync<StatementListResponse>(rangeHttpResponse, ct);
        Assert.Contains(rangeResponse.Statements, candidate => candidate.StatementId == payloadTraceHit.StatementId);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{livePath}/statements/{map.StatementMappings.Count}", ct)).StatusCode);

        var invalidRangeResponse = await http.GetAsync($"{livePath}/records?from=2&to=1", ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidRangeResponse.StatusCode);
        Assert.Contains("less than or equal", (await ReadRequiredAsync<ControlApiErrorResponse>(invalidRangeResponse, ct)).Error);

        var missingLiveResponse = await http.GetAsync(
            $"/api/runs/{Guid.NewGuid()}/projects/{Uri.EscapeDataString(project.ProjectStableKey)}/snapshot?tick={payloadTraceHit.TickSeq}",
            ct);
        Assert.Equal(HttpStatusCode.NotFound, missingLiveResponse.StatusCode);

        var invalidHttpResponse = await http.PostAsJsonAsync(
            "/api/inspect",
            new InspectCommandRequest(Guid.Empty, project.ProjectStableKey, payloadTraceHit.StatementId, "payload.Detail.Message"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidHttpResponse.StatusCode);

        var missingRunHttpResponse = await http.PostAsJsonAsync(
            "/api/inspect",
            new InspectCommandRequest(Guid.NewGuid(), project.ProjectStableKey, payloadTraceHit.StatementId, "payload.Detail.Message"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.NotFound, missingRunHttpResponse.StatusCode);
        var missingRunResponse = await ReadRequiredAsync<InspectResponse>(missingRunHttpResponse, ct);
        Assert.Equal(InspectResponseStatus.RunNotFound, missingRunResponse.Status);

        var missingProjectHttpResponse = await http.PostAsJsonAsync(
            "/api/inspect",
            new InspectCommandRequest(run.RunId, "tests/missing-project", payloadTraceHit.StatementId, "payload.Detail.Message"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.NotFound, missingProjectHttpResponse.StatusCode);
        var missingProjectResponse = await ReadRequiredAsync<InspectResponse>(missingProjectHttpResponse, ct);
        Assert.Equal(InspectResponseStatus.ProjectNotFound, missingProjectResponse.Status);

        var inspectHttpResponse = await http.PostAsJsonAsync(
            "/api/inspect",
            new InspectCommandRequest(run.RunId, project.ProjectStableKey, payloadTraceHit.StatementId, "payload.Detail.Message"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.OK, inspectHttpResponse.StatusCode);
        using (var inspectJson = JsonDocument.Parse(await inspectHttpResponse.Content.ReadAsStringAsync(ct)))
        {
            Assert.Equal("success", inspectJson.RootElement.GetProperty("status").GetString());
            Assert.Equal(project.ProjectStableKey, inspectJson.RootElement.GetProperty("projectStableKey").GetString());
        }
        var inspectResponse = await ReadRequiredAsync<InspectResponse>(inspectHttpResponse, ct);
        Assert.Equal(InspectResponseStatus.Success, inspectResponse.Status);
        Assert.Equal(run.RunId, inspectResponse.RunId);
        Assert.Equal(project.ProjectStableKey, inspectResponse.ProjectStableKey);
        Assert.NotNull(inspectResponse.Result);
        Assert.Equal(VariableKind.String, inspectResponse.Result.Kind);
        Assert.Equal("deep-hello-inspect", inspectResponse.Result.Summary);

        var freezeHttpResponse = await http.PostAsJsonAsync(
            "/api/freeze",
            new FreezeCommandRequest("control api e2e"),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.OK, freezeHttpResponse.StatusCode);
        var freezeResponse = await ReadRequiredAsync<FreezeCommandResponse>(freezeHttpResponse, ct);
        Assert.Equal(FreezeCommandStatus.Success, freezeResponse.Status);
        Assert.NotNull(freezeResponse.RecordingPath);
        Assert.True(Directory.Exists(freezeResponse.RecordingPath));
        Assert.Equal(Path.GetFileName(freezeResponse.RecordingPath), freezeResponse.RecordingId);

        // Both layers of the same tick from HTTP remain with the same contents in the Recording frozen right after.
        var timelinePath = Assert.Single(
            Directory.GetFiles(freezeResponse.RecordingPath, "execution-timeline.jsonl", SearchOption.AllDirectories),
            path => IsRecordingFileForProject(path, project.ProjectStableKey));
        var timeline = JsonLines.Parse(await File.ReadAllTextAsync(timelinePath, ct));
        var recordedTick = Assert.Single(timeline, line =>
            line.GetProperty("type").GetString() == "tick" && line.GetProperty("tick").GetUInt64() == payloadTraceHit.TickSeq);
        Assert.Equal(activityRecord.TickAt, recordedTick.GetProperty("at").GetDateTimeOffset());
        var recordedStatement = Assert.Single(timeline, line =>
            line.GetProperty("type").GetString() == "stmt" && line.GetProperty("stmtId").GetInt32() == payloadTraceHit.StatementId);
        Assert.Contains(payloadTraceHit.TickSeq, recordedStatement.GetProperty("ticks").EnumerateArray().Select(tick => tick.GetUInt64()));

        var traceLogPath = Assert.Single(
            Directory.GetFiles(freezeResponse.RecordingPath, "trace-log.jsonl", SearchOption.AllDirectories),
            path => IsRecordingFileForProject(path, project.ProjectStableKey));
        var traceLog = JsonLines.Parse(await File.ReadAllTextAsync(traceLogPath, ct));
        var recordedHit = Assert.Single(traceLog, line =>
            line.TryGetProperty("locals", out _)
            && line.GetProperty("tick").GetUInt64() == payloadTraceHit.TickSeq
            && line.GetProperty("stmtId").GetInt32() == payloadTraceHit.StatementId
            && line.GetProperty("thread").GetInt32() == payloadTraceHit.ThreadId);
        Assert.Equal(livePayloadHit.At, recordedHit.GetProperty("at").GetDateTimeOffset());
        // locals is the array of value trees of Locals (name, type, kind and summary, in order).
        var recordedValues = recordedHit.GetProperty("locals").EnumerateArray().ToList();
        Assert.Equal(livePayloadHit.Locals.Count, recordedValues.Count);
        for (var i = 0; i < recordedValues.Count; i++)
        {
            var variable = livePayloadHit.Locals[i];
            Assert.Equal(variable.Name, recordedValues[i].GetProperty("name").GetString());
            Assert.Equal(variable.Summary, recordedValues[i].GetProperty("summary").GetString());
            Assert.Equal(variable.TypeName, recordedValues[i].GetProperty("type").GetString());
            Assert.Equal(variable.Kind == VariableKind.Object, recordedValues[i].GetProperty("kind").GetString() == "object");
        }

        // The frozen Recording opens directly with the id in the response, and reads equivalent to the live Capture of the same tick (the real IO path of round-trip identity).
        var recordingId = freezeResponse.RecordingId!;
        var recordingSummary = Assert.Single((await host.GetRecordingsAsync(ct)).Recordings, candidate => candidate.RecordingId == recordingId);
        var lease = await host.OpenRecordingAsync(recordingId, ct);
        Assert.NotNull(lease);
        var recordingRun = Assert.Single(recordingSummary.Runs, candidate => candidate.RunId == run.RunId);
        Assert.Contains(recordingRun.Projects, candidate => candidate.ProjectStableKey == project.ProjectStableKey);

        var liveTrace = host.CaptureTraceTickHistory(run.RunId, project.BuildId, payloadTraceHit.TickSeq, payloadTraceHit.TickSeq);
        var openedTrace = host.CaptureTraceTickHistory(recordingId, run.RunId, project.BuildId, payloadTraceHit.TickSeq, payloadTraceHit.TickSeq);
        Assert.NotNull(liveTrace);
        Assert.NotNull(openedTrace);
        var openedHit = Assert.Single(
            Assert.Single(openedTrace.Records).Events.OfType<TraceHitEntry>(),
            hit => hit.StatementId == payloadTraceHit.StatementId && hit.ThreadId == payloadTraceHit.ThreadId);
        var liveHit = Assert.Single(
            Assert.Single(liveTrace.Records).Events.OfType<TraceHitEntry>(),
            hit => hit.StatementId == payloadTraceHit.StatementId && hit.ThreadId == payloadTraceHit.ThreadId);
        Assert.Equal((liveHit.BuildId, liveHit.At), (openedHit.BuildId, openedHit.At));
        Assert.Equal(
            liveHit.Locals.Concat(liveHit.WatchExpressions).Select(variable => (variable.Name, variable.Summary)),
            openedHit.Locals.Concat(openedHit.WatchExpressions).Select(variable => (variable.Name, variable.Summary)));

        // The coordinate system (the bundled Map and the storage location) points at builds/ on the Recording side.
        var recordingProject = host.GetRecordingProject(recordingId, run.RunId, project.BuildId);
        Assert.NotNull(recordingProject);
        Assert.Equal(project.BuildId, recordingProject.InstrumentationMap!.BuildId);
        Assert.StartsWith(freezeResponse.RecordingPath, recordingProject.BuildSnapshotDirectory, StringComparison.OrdinalIgnoreCase);

        await ControlApiRecordingReports.AssertListedWhileOpenAsync(http, lease, recordingId, run.RunId, project.BuildId, ct);
        Assert.Null(host.CaptureTraceTickHistory(recordingId, run.RunId, project.BuildId, payloadTraceHit.TickSeq, payloadTraceHit.TickSeq));

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    /// <summary>The closed loop of an AI: place a set (the debugger adds the anchors) → make it the current set → binding → values → feedback → rejection by the row endpoint → restore the current set → remove. Also pins the HTTP status of rejections.</summary>
    [Fact]
    public async Task ControlApi_ShouldRoundTripObservationConfiguration_WithAcceptanceAndFeedback()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_root, ".rtd"));
        await using var host = new DebuggerHost(new DebuggerHostOptions
        {
            Port = TestPorts.DebuggerServer,
            RtdRootPath = _root,
        });
        await host.StartAsync(ct);

        var callback = new RecordingObservationTickCallback();
        await using var handle = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
        var (_, observedProject, payloadTraceHit) =
            await DebuggeeScenario.RegisterProcessAndCapturePayloadTraceHitAsync(host, handle, callback);
        const string SetId = "ai-probe";
        var setPath = "/api/config/observation/sets/" + SetId;
        var rowPath = $"{setPath}/rows/{Uri.EscapeDataString(observedProject.ProjectStableKey)}/{payloadTraceHit.StatementId}";

        using var http = await AccessTokenFile.CreateHttpClientAsync(TestPorts.DebuggerServer, ct);

        // 1) Whole replacement of a set: a row with expressions on the payload statement (the anchor is omitted). Making it the current set puts Bound in the Acceptance Result synchronously
        var putSetResponse = await http.PutAsJsonAsync(
            setPath,
            new ObservationSetDocument(
                Name: "AI の調べ",
                Rows: [new ObservationSetRowDocument(observedProject.ProjectStableKey, payloadTraceHit.StatementId, new TraceDocument(Expressions: [new("payload.Detail.Message"), ControlApiWatchExpressionExtent.Numbers]), Note: "payload の通過")]),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.OK, putSetResponse.StatusCode);
        var putSet = await ReadRequiredAsync<ObservationConfigurationAcceptance>(putSetResponse, ct);
        Assert.Equal((true, 2L), (putSet.IsAccepted, putSet.Revision));

        var currentResponse = await http.PutAsJsonAsync("/api/config/observation/current-set", new CurrentSetRequest(SetId), ControlApiJson.Options, ct);
        var current = await ReadRequiredAsync<ObservationConfigurationAcceptance>(currentResponse, ct);
        Assert.Equal((HttpStatusCode.OK, 3L), (currentResponse.StatusCode, current.Revision));
        var tracepointReport = Assert.Single(current.BindingReports, report => report.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint && report.BuildId == observedProject.BuildId);
        Assert.Equal(
            [(payloadTraceHit.StatementId, ObservationConfigurationEntryBindingStatus.Bound)],
            tracepointReport.EntryResults.Select(entry => (entry.StatementId, entry.Status)));
        var watchExpressionReport = Assert.Single(current.BindingReports, report => report.ObservationConfigurationKind == ObservationConfigurationKind.WatchExpression && report.BuildId == observedProject.BuildId);
        Assert.Equal([("payload.Detail.Message", ObservationConfigurationEntryBindingStatus.Bound), (ControlApiWatchExpressionExtent.Numbers.Expression!, ObservationConfigurationEntryBindingStatus.Bound)], watchExpressionReport.EntryResults.Select(entry => (entry.Expression!, entry.Status)));

        // 2) Read the intent, binding and compile feedback (asynchronous) with GET
        ObservationConfigurationResponse? configuration = null;
        await TestWait.UntilAsync(
            async () =>
            {
                using var response = await http.GetAsync("/api/config/observation", ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                configuration = await ReadRequiredAsync<ObservationConfigurationResponse>(response, ct);
                return configuration.AppliedReports.Any(feedback =>
                    feedback.BuildId == observedProject.BuildId && feedback.Revision == 3
                    && feedback.WatchExpressionResults.Any(result => result.Expression == "payload.Detail.Message" && result.Status == TraceValueExpressionCompilationStatus.Accepted));
            },
            "GET /api/config/observation exposes the accepted compile feedback of the Watch Expression",
            ct);
        Assert.Equal((3L, SetId), (configuration!.Revision, configuration.CurrentSet));
        Assert.Equal([SetId, ObservationSetDefaultId], configuration.Sets.Keys.Order(StringComparer.Ordinal));
        var set = configuration.Sets[SetId];
        Assert.Equal("AI の調べ", set.Name);
        var row = Assert.Single(set.Rows!);
        Assert.Equal((observedProject.ProjectStableKey, (int?)payloadTraceHit.StatementId, "payload の通過"), (row.Project, row.StatementId, row.Note));
        Assert.Equal([new WatchExpressionDocument("payload.Detail.Message"), ControlApiWatchExpressionExtent.Numbers], row.Trace!.Expressions);
        // The omitted anchor is added from the connected build and is in the intent.
        Assert.NotNull(row.Anchor);
        Assert.False(string.IsNullOrEmpty(row.Anchor.Text));
        Assert.NotNull(configuration.Persistence.DirectoryPath);

        // 3) Values flow (a TraceHit that includes the Watch Expression values)
        var hitsBefore = callback.TraceHits.Count;
        await TestWait.UntilAsync(
            async () =>
            {
                if (ControlApiWatchExpressionExtent.HasHitWithElementsCopied(callback.TraceHits.Skip(hitsBefore), payloadTraceHit.StatementId, summaryOnly: "payload.Detail.Message"))
                {
                    return true;
                }

                await handle.SendLineAsync(TestConstants.DebugeeCommands.Trace);
                return false;
            },
            "TraceHit carrying the Watch Expression value received after PUT",
            ct);

        // 4) Mapping of rejections: input validation = 400 (the body is the Acceptance Result), missing row or set = 404, inconsistency between the body and the URL = 400 (error body)
        var invalidWaitResponse = await http.PutAsJsonAsync(
            rowPath,
            new ObservationSetRowDocument(Trace: new TraceDocument(Expressions: [new("payload.Detail.Message")]), Wait: new WaitDocument(JsonSerializer.SerializeToElement(0))),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidWaitResponse.StatusCode);
        var invalidWait = await ReadRequiredAsync<ObservationConfigurationAcceptance>(invalidWaitResponse, ct);
        Assert.False(invalidWait.IsAccepted);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidWait, Assert.Single(invalidWait.ValidationErrors).Kind);
        Assert.Equal(3, invalidWait.Revision);

        // A rejection remains not only in the response but also in a Notice (the only path by which anyone other than the receiver of the response learns of it). A 400 for the JSON format does not reach the orchestrator, so it is not there.
        var noticesResponse = await http.GetAsync("/api/notices", ct);
        Assert.Equal(HttpStatusCode.OK, noticesResponse.StatusCode);
        var rejectedNotice = Assert.Single((await ReadRequiredAsync<NoticeListResponse>(noticesResponse, ct)).Notices, notice => notice.Kind == NoticeKind.ObservationConfigurationRejected);
        Assert.Equal((observedProject.ProjectStableKey, SetId, payloadTraceHit.StatementId, 3L), (rejectedNotice.ProjectStableKey, rejectedNotice.EntryId, rejectedNotice.StatementId, rejectedNotice.Revision));
        Assert.Empty((await ReadRequiredAsync<NoticeListResponse>(await http.GetAsync("/api/notices?after=" + rejectedNotice.Sequence, ct), ct)).Notices);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/api/notices?after=abc", ct)).StatusCode);

        var missingRowResponse = await http.DeleteAsync($"{setPath}/rows/{Uri.EscapeDataString(observedProject.ProjectStableKey)}/99999", ct);
        Assert.Equal(HttpStatusCode.NotFound, missingRowResponse.StatusCode);
        Assert.Equal(ObservationConfigurationValidationErrorKind.EntryNotFound, Assert.Single((await ReadRequiredAsync<ObservationConfigurationAcceptance>(missingRowResponse, ct)).ValidationErrors).Kind);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync("/api/config/observation/sets/no-such-set", ct)).StatusCode);

        var mismatchResponse = await http.PutAsJsonAsync(
            rowPath,
            new ObservationSetRowDocument(StatementId: payloadTraceHit.StatementId + 1),
            ControlApiJson.Options,
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, mismatchResponse.StatusCode);
        Assert.Contains("do not match the URL", (await ReadRequiredAsync<ControlApiErrorResponse>(mismatchResponse, ct)).Error);
        var nonIntegerResponse = await http.DeleteAsync($"{setPath}/rows/{Uri.EscapeDataString(observedProject.ProjectStableKey)}/first", ct);
        Assert.Equal(HttpStatusCode.BadRequest, nonIntegerResponse.StatusCode);
        Assert.Equal(3, (await ReadRequiredAsync<ObservationConfigurationResponse>(await http.GetAsync("/api/config/observation", ct), ct)).Revision);

        // 5) Restore the current set to `default`: the contents of this set's rows remain. A set that does not exist = 404, a body without setId = 400
        var backResponse = await http.PutAsJsonAsync("/api/config/observation/current-set", new CurrentSetRequest(ObservationSetDefaultId), ControlApiJson.Options, ct);
        Assert.Equal((HttpStatusCode.OK, 4L), (backResponse.StatusCode, (await ReadRequiredAsync<ObservationConfigurationAcceptance>(backResponse, ct)).Revision));
        var afterBack = await ReadRequiredAsync<ObservationConfigurationResponse>(await http.GetAsync("/api/config/observation", ct), ct);
        Assert.Equal((ObservationSetDefaultId, 1), (afterBack.CurrentSet, afterBack.Sets[SetId].Rows!.Count));
        var missingSetResponse = await http.PutAsJsonAsync("/api/config/observation/current-set", new CurrentSetRequest("no-such-set"), ControlApiJson.Options, ct);
        Assert.Equal((HttpStatusCode.NotFound, ObservationConfigurationValidationErrorKind.EntryNotFound), (missingSetResponse.StatusCode, Assert.Single((await ReadRequiredAsync<ObservationConfigurationAcceptance>(missingSetResponse, ct)).ValidationErrors).Kind));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PutAsJsonAsync("/api/config/observation/current-set", new { }, ControlApiJson.Options, ct)).StatusCode);

        // 6) Remove: deleting the set deletes it together with its rows, and the other sets remain
        var deleteResponse = await http.DeleteAsync(setPath, ct);
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        Assert.Equal(5, (await ReadRequiredAsync<ObservationConfigurationAcceptance>(deleteResponse, ct)).Revision);
        var afterDelete = await ReadRequiredAsync<ObservationConfigurationResponse>(await http.GetAsync("/api/config/observation", ct), ct);
        Assert.Equal(5, afterDelete.Revision);
        Assert.Equal([ObservationSetDefaultId], afterDelete.Sets.Keys);

        await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(handle);
    }

    private const string ObservationSetDefaultId = RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration.ObservationSet.DefaultId;

    private static bool IsStatementExecuted(IReadOnlyList<int> words, int statementId)
        => statementId >= 0
           && statementId / 32 < words.Count
           && (words[statementId / 32] & (1 << (statementId % 32))) != 0;

    private static bool IsRecordingFileForProject(string path, string projectStableKey)
        => path.Replace('\\', '/').Contains($"/{projectStableKey}/", StringComparison.Ordinal);
}
