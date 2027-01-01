using System.Diagnostics;
using System.Net.Http.Json;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Infrastructure.ControlApi;
using RealtimeDebugger.Observation.Public.ControlApi;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Browser.Support;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Harness.Debugger;

namespace RealtimeDebugger.Tests.Browser;

/// <summary>
/// WebAssembly smoke: a debuggee running in the browser (`dev/samples/BlazorWasmSample`) is registered, hits and Execution Nodes arrive, and
/// parent and child nodes connect across projects (the child of the `CounterService.Increment` node is the `Class1.Add` node of `SampleLibrary`).
/// </summary>
/// <remarks>
/// The sample is served already built by the dev server (`dotnet run --no-build`). A browser debuggee cannot read environment variables, and its connection target is the product's default (port 5700),
/// so a script that runs before the page points only the connection target at the test's port (so that it runs even with the debugger under development open).
/// </remarks>
[Collection(DebuggeeIntegrationCollections.Browser)]
[Trait("Category", "Integration")]
public sealed class WasmExecutionNodeSmokeTests(LiveBrowserDebuggerHost host)
{
    private const string SampleName = "BlazorWasmSample";
    private const string LibraryName = "SampleLibrary";

    [Fact]
    public async Task WasmDebuggee_ShouldRegister_AndSendHitsWithNodesParentedAcrossProjects()
    {
        host.RequireBrowser();
        var ct = Xunit.TestContext.Current.CancellationToken;
        var sampleDirectory = Path.Combine(FindSolutionRoot(), "dev", "samples", SampleName);
        var (appMap, libraryMap, configuration) = ReadSampleMaps(sampleDirectory);

        await using var session = await host.StartAsync();
        await using var server = StartSampleServer(sampleDirectory, configuration);
        await server.WaitForLineAsync(line => line.Contains("Now listening on", StringComparison.Ordinal), ct);

        // Move the UI's tab to the debuggee's page (this test does not look at the UI). The connection target is redirected before the page's scripts
        var cdp = session.Cdp;
        await cdp.EnableAsync("Page", ct);
        await cdp.AddScriptOnNewDocumentAsync(RedirectObservationChannelScript(session.ObservationPort), ct);
        await cdp.NavigateAsync($"http://localhost:{TestPorts.WasmSampleServer}/", ct);

        // 1) Registration: 2 projects, the app and the library, appear in the run. The instrumentation starts connecting when instrumented code first runs, so wait while pressing "+1"
        //    (Home → CounterService.Increment (app) → Class1.Add (library))
        const string clickIncrement = "(() => { const b = Array.from(document.querySelectorAll('button')).find(b => b.textContent.trim() === '+1'); if (b) b.click(); return String(!!b); })()";
        using var http = await AccessTokenFile.CreateHttpClientAsync(session.ObservationPort, ct);
        RunSummary? run = null;
        try
        {
            // Split the wait into 2, so that the page load and wasm startup (over 10 seconds on a slow runner; time on the browser side, unrelated to the debugger) and
            // the registration processing on the debugger side do not share 1 limit. Which one timed out also appears in the failure message
            //    The first waits as long as there is progress: on a slow runner, fetching the wasm files (a little over 200) does not fit in 1 limit.
            //    Progress is the number of files the page went to fetch. If it stops, it times out after 1 limit
            const string socketsAndResources =
                "`sockets=${(window.__rtdSockets || []).length} resources=${performance.getEntriesByType('resource').length}`";
            await TestWait.UntilWhileProgressingAsync(
                async () =>
                {
                    await cdp.EvaluateAsync(clickIncrement, ct);
                    return await cdp.EvaluateAsync(socketsAndResources, ct);
                },
                observed => observed is not null && !observed.StartsWith("sockets=0 ", StringComparison.Ordinal),
                observed => observed?[(observed.IndexOf(' ') + 1)..],
                "the WebAssembly debuggee started connecting (WebSockets the page opened; progress = files the page fetched)",
                ct);

            await TestWait.UntilAsync(
                async () =>
                {
                    await cdp.EvaluateAsync(clickIncrement, ct);
                    var runs = await http.GetFromJsonAsync<RunListResponse>("/api/runs", ControlApiJson.Options, ct);
                    run = runs!.Runs.FirstOrDefault(candidate =>
                        candidate.Projects.Any(project => project.BuildId == appMap.BuildId) && candidate.Projects.Any(project => project.BuildId == libraryMap.BuildId));
                    return run != null;
                },
                "the WebAssembly debuggee registered its two projects",
                ct);
        }
        catch (TimeoutException ex)
        {
            // A browser debuggee is silent by default (instrumentation logs only with ?rtdlog=console), so on failure attach the state of the page
            //    Makes it possible to decide from the message whether it is only slow (loading is progressing) or failed (exceptions, files that could not be fetched)
            var page = await cdp.EvaluateAsync(PageStateScript, ct);
            throw new TimeoutException($"{ex.Message} page: {page} (sample server log: {server.LogPath})", ex);
        }

        // 2) Place Tracepoints on all statements of both projects (a call of a method with a Tracepoint becomes a node)
        await AppControlApi.PutAsync(session.ObservationPort, "/api/config/observation/sets/default", AllStatementsTracepoints(appMap, libraryMap), ct);

        //    A browser debuggee also returns Applied Reports: wait until both builds finish applying up to the current revision
        await AppControlApi.WaitForObservationConfigurationAppliedAsync(session.ObservationPort, run!.RunId, [appMap.BuildId, libraryMap.BuildId], ct);

        // 3) Keep pressing "+1", and wait until the parent of the node of a library hit is a node of the app
        var recordsPath = $"/api/runs/{run!.RunId}/projects/{Uri.EscapeDataString(libraryMap.ProjectStableKey!)}/records?from=1&to={ulong.MaxValue}";
        (ExecutionNodeEntry Node, ExecutionNodeEntry Parent)? crossing = null;
        await TestWait.UntilAsync(
            async () =>
            {
                await cdp.EvaluateAsync(clickIncrement, ct);
                var trace = (await http.GetFromJsonAsync<LiveRecordsResponse>(recordsPath, ControlApiJson.Options, ct))!.Trace;
                var nodes = trace.ExecutionNodes.ToDictionary(node => node.NodeId);
                crossing = trace.Records
                    .SelectMany(record => record.Events.OfType<TraceHitEntry>())
                    .Where(hit => nodes.ContainsKey(hit.ExecutionNodeId) && nodes.ContainsKey(nodes[hit.ExecutionNodeId].ParentNodeId))
                    .Select(hit => ((ExecutionNodeEntry, ExecutionNodeEntry)?)(nodes[hit.ExecutionNodeId], nodes[nodes[hit.ExecutionNodeId].ParentNodeId]))
                    .FirstOrDefault(pair => pair!.Value.Item2.BuildId == appMap.BuildId);
                return crossing != null;
            },
            "a hit of the library whose node is parented by a node of the app",
            ct);

        // The node of a library hit belongs to the library project, and its parent is a node of the app project (the node list of the response also has ancestors of other projects)
        var (node, parent) = crossing!.Value;
        Assert.Equal(libraryMap.BuildId, node.BuildId);
        Assert.Equal(appMap.BuildId, parent.BuildId);
        Assert.True(parent.NodeId < node.NodeId);
        // The entry of a node is a statement in the Map of its own project (the entry of the method)
        Assert.Equal(node.EntryStatementId, libraryMap.StatementMappings[node.EntryStatementId].ExecutionNodeEntryStatementId);
        Assert.Equal(parent.EntryStatementId, appMap.StatementMappings[parent.EntryStatementId].ExecutionNodeEntryStatementId);
        // The browser has 1 thread
        Assert.Equal(parent.ThreadId, node.ThreadId);

        // 4) Loop iterations: start the automatic loop (the for of CounterService.Step calls the library's Add on each iteration).
        //    Wait until the parent of an Add node is an iteration node of the app from iteration 2 on
        const string clickLoop = "(() => { const b = Array.from(document.querySelectorAll('button')).find(b => b.textContent.includes('Start automatic loop')); if (b) b.click(); return String(!!b); })()";
        await cdp.EvaluateAsync(clickLoop, ct);
        (ExecutionNodeEntry Iteration, ExecutionNodeEntry Method)? looped = null;
        await TestWait.UntilAsync(
            async () =>
            {
                var trace = (await http.GetFromJsonAsync<LiveRecordsResponse>(recordsPath, ControlApiJson.Options, ct))!.Trace;
                var nodes = trace.ExecutionNodes.ToDictionary(candidate => candidate.NodeId);
                looped = trace.ExecutionNodes
                    .Where(candidate => candidate.BuildId == appMap.BuildId && candidate.Iteration >= 2 && nodes.ContainsKey(candidate.ParentNodeId))
                    .Where(candidate => trace.ExecutionNodes.Any(child => child.ParentNodeId == candidate.NodeId && child.BuildId == libraryMap.BuildId))
                    .Select(candidate => ((ExecutionNodeEntry, ExecutionNodeEntry)?)(candidate, nodes[candidate.ParentNodeId]))
                    .FirstOrDefault();
                return looped != null;
            },
            "a node of the library parented by a loop iteration node of the app",
            ct);

        // The entry of the iteration node is the head statement of the loop, and the parent is the node of its method (iteration 0)
        var (iterationNode, methodNode) = looped!.Value;
        Assert.Contains(appMap.LoopMappings, loop => loop.HeadStatementId == iterationNode.EntryStatementId);
        Assert.Equal((appMap.BuildId, 0L), (methodNode.BuildId, methodNode.Iteration));
        Assert.Equal(appMap.StatementMappings[iterationNode.EntryStatementId].ExecutionNodeEntryStatementId, methodNode.EntryStatementId);
        Assert.Empty(appMap.LoopUnanalyzedEntryStatementIds);
    }

    /// <summary>The state of the page to attach on failure (how far it loaded, exceptions, files that could not be fetched).</summary>
    /// <remarks>
    /// <c>loadPercent</c> is the value Blazor advances during startup (empty = the startup script has not run yet). <c>resources</c> is the number of files it went to fetch,
    /// <c>failed</c> is the HTTP failures, and <c>lastResources</c> is the last 5 it went to fetch (where it stopped).
    /// </remarks>
    private const string PageStateScript =
        """
        (() => {
            const resources = performance.getEntriesByType('resource');
            return JSON.stringify({
                href: location.href,
                title: document.title,
                readyState: document.readyState,
                msSinceNavigation: Math.round(performance.now()),
                loadPercent: getComputedStyle(document.documentElement).getPropertyValue('--blazor-load-percentage').trim(),
                blazor: typeof window.Blazor,
                resources: resources.length,
                failed: resources.filter(r => r.responseStatus >= 400).map(r => `${r.responseStatus} ${r.name}`),
                lastResources: resources.slice(-5).map(r => `${r.name.split('/').pop()} @${Math.round(r.startTime)}ms +${Math.round(r.duration)}ms`),
                errors: window.__rtdPageErrors,
                sockets: window.__rtdSockets,
                body: document.body.innerText.slice(0, 300),
            });
        })()
        """;

    /// <summary>Points only the debuggee's connection target (the product's default) at the port of the test's host.</summary>
    private static string RedirectObservationChannelScript(int observationPort)
        => $$"""
            (() => {
                const Native = window.WebSocket;
                window.__rtdSockets = [];
                // Material for failures: exceptions of the page and files that could not be fetched (listening in the capture phase also receives load failures of elements)
                window.__rtdPageErrors = [];
                window.addEventListener('error', e => window.__rtdPageErrors.push(
                    e.message ? `error: ${e.message}` : `load failed: ${(e.target && (e.target.src || e.target.href)) || e.type}`), true);
                window.addEventListener('unhandledrejection', e => window.__rtdPageErrors.push(`rejection: ${e.reason}`));
                window.WebSocket = new Proxy(Native, {
                    construct(target, args) {
                        window.__rtdSockets.push(String(args[0]));
                        if (typeof args[0] === 'string') {
                            args[0] = args[0].replace('ws://localhost:5700/', 'ws://localhost:{{observationPort}}/');
                        }
                        return new target(...args);
                    },
                });
            })();
            """;

    private static LoggedProcess StartSampleServer(string sampleDirectory, string configuration)
    {
        var startInfo = new ProcessStartInfo(DotnetHost.Path) { WorkingDirectory = sampleDirectory };
        foreach (var argument in (string[])["run", "--no-build", "--no-launch-profile", "-c", configuration])
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["ASPNETCORE_URLS"] = $"http://localhost:{TestPorts.WasmSampleServer}";
        startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        var logPath = Path.Combine(FindSolutionRoot(), "artifacts", "test-logs", "wasm-sample-server.log");
        return LoggedProcess.Start("wasm sample server", startInfo, logPath);
    }

    /// <summary>The Instrumentation Maps of the app and the library in the built sample (the configuration built last).</summary>
    private static (ProjectInstrumentationMap App, ProjectInstrumentationMap Library, string Configuration) ReadSampleMaps(string sampleDirectory)
    {
        var appAssembly = Directory.EnumerateFiles(Path.Combine(sampleDirectory, "bin"), SampleName + ".dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault() ?? throw new InvalidOperationException($"{SampleName} was not found. Build it first.");
        var outputDirectory = Path.GetDirectoryName(appAssembly)!;
        // bin/<configuration>/<TFM>/BlazorWasmSample.dll
        var configuration = Path.GetFileName(Path.GetDirectoryName(outputDirectory)!);
        return (
            IlEngineHarness.ReadEmbeddedMap(appAssembly),
            IlEngineHarness.ReadEmbeddedMap(Path.Combine(outputDirectory, LibraryName + ".dll")),
            configuration);
    }

    private static string AllStatementsTracepoints(params ProjectInstrumentationMap[] maps)
    {
        var rows = string.Join(", ", maps.SelectMany(map => Enumerable.Range(0, map.StatementMappings.Count)
            .Select(id => $$"""{ "project": "{{map.ProjectStableKey}}", "statementId": {{id}}, "trace": { } }""")));
        return $$"""{ "rows": [ {{rows}} ] }""";
    }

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
