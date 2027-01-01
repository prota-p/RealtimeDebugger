using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.Trace;

/// <summary>
/// Verifies real debuggee → Tracepoint → Flight Recorder → the store's reader → the Trace Log pane in 1 test.
/// Rows flow, a row click makes Code jump to the statement, and Values shows the Latest Recorded Value of that statement (panes are linked through FocusState).
/// </summary>
[Collection(DebuggeeIntegrationCollections.C)]
[Trait("Category", "Integration")]
public sealed class UiTraceLogE2ETests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-tracelog-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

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
    public async Task TracepointHits_ShouldFlowIntoTraceLog_AndRowClickJumpsCode()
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
        context.Services.AddSingleton<ISourceFileReader, TestSourceFileReader>();

        var debuggerHost = context.Services.GetRequiredService<DebuggerHost>();
        context.Services.ActivateDebuggerUi();
        await debuggerHost.StartAsync(ct);

        try
        {
            await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            var store = context.Services.GetRequiredService<IObservationState>();
            var focus = context.Services.GetRequiredService<FocusState>();

            // 1) When the run and the project (with the Map loaded) appear in the store, put the Focus on that project and place Tracepoints on all statements
            RunState? run = null;
            RunProjectState? project = null;
            await TestWait.UntilAsync(
                // The port of the observation server is shared, so the run of this test's own debuggee is selected by process id, and the project by name (the debuggee also has WorkloadLibrary, and the dictionary order is not fixed).
                () => (run = store.Runs.FirstOrDefault(candidate => candidate.ProcessId == debuggee.ProcessId)) is not null && (project = run.Projects.FirstOrDefault(candidate => candidate.ProjectName == "WorkloadApp")) is not null,
                "run and WorkloadApp project appeared in the store",
                ct);
            focus.SelectRun(run!.RunId, project!.BuildId, fileIndex: null);
            var observedProcess = debuggerHost.GetProcesses().Single(process => process.RunId == run.RunId);
            var revision = await DebuggeeScenario.EnableAllTracepointsAsync(debuggerHost, observedProcess.GetProject(project.BuildId)!, ct);

            var traceLog = context.Render<TraceLogPane>();
            var code = context.Render<CodeViewPane>();
            var values = context.Render<ValuesPane>();

            // 2) Wait by the Applied Report until it takes effect, then send trace once, and hit rows flow (tree order: they go under the method nodes looked up from the real node table).
            //    Main has been running since before the Tracepoints were placed, so its hits appear without a node (at the root level) (observation.md「Execution Node（節）」).
            //    The ctor of InspectPayload called in trace starts after the application, so it becomes a node, and its hits go under the node
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, revision, ct);
            await debuggee.SendLineAsync(TestConstants.DebugeeCommands.Trace);
            await TestWait.UntilAsync(
                () => (debuggerHost.CaptureTraceTickHistory(run.RunId, project.BuildId, 1, ulong.MaxValue)?.Records ?? [])
                    .SelectMany(record => record.Hits()).Any(hit => hit.ExecutionNodeId != 0),
                "a hit inside a node of the single 'trace' command recorded",
                ct);
            traceLog.WaitUntil(() =>
            {
                Assert.NotEmpty(traceLog.FindAll("[data-row-kind=methodNode]"));
                Assert.Contains(traceLog.FindAll("[data-row-kind=hit]"), row => row.GetAttribute("data-tree-depth") != "0");
            });
            var pane = traceLog.Find("[data-pane-content=TraceLog]");
            Assert.Equal("true", pane.GetAttribute("data-follow"));
            Assert.Equal("false", pane.GetAttribute("data-head-truncated"));
            Assert.Equal("tree", pane.GetAttribute("data-order"));

            // 3) Clicking a hit row (the time and value part) = a jump to that statement and pinning to the tick of that row (the source stays LIVE). Code switches the file and renders the segment as selected, and Values shows the recorded value of that statement
            var statementId = int.Parse(traceLog.FindAll("[data-row-kind=hit]")[0].GetAttribute("data-stmt-id")!);
            await BunitClicks.ClickAsync(traceLog, () => traceLog.FindAll("[data-row-kind=hit]")[0]);

            code.WaitUntil(
                () =>
                {
                    Assert.Equal(statementId, focus.StatementId);
                    Assert.NotNull(focus.FileIndex);
                    Assert.NotNull(focus.TickSeq);
                    Assert.Equal(FocusMode.Live, focus.Mode);
                    Assert.Equal("true", code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-selected"));
                });

            values.WaitUntil(
                () =>
                {
                    var pane = values.Find("[data-pane-content=Values]");
                    Assert.Equal("recorded", pane.GetAttribute("data-values-state"));
                    Assert.Equal(statementId.ToString(), pane.GetAttribute("data-stmt-id"));
                    Assert.Equal("true", pane.GetAttribute("data-run-running"));
                });

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }
}
