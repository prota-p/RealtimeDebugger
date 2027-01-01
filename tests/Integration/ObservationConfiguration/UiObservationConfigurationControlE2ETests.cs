using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.ObservationConfiguration;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Components.StatusBar;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.ObservationConfiguration;

/// <summary>
/// Runs the configuration and control UI in one pass from zero configuration: gutter T → recording starts → an expression in the Inspect field of Values and `Watch` →
/// a node from the Watch Expression appears in the next hit → gutter W (indefinite) → held → released by deleting the row in the Observation Sets list.
/// </summary>
/// <remarks>Unit tests own the details of each operation (pending, rejection, duplicates); this checks only that the loop (request → acceptance → debuggee → Execution Facts → Projection → DOM) closes.</remarks>
[Collection(DebuggeeIntegrationCollections.B)]
[Trait("Category", "Integration")]
public sealed class UiObservationConfigurationControlE2ETests : IDisposable
{
    // Has a configuration output location only for this test, to start from an empty intent.
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-config-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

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
    public async Task GutterAndObservationSets_ShouldDriveTheWholeObservationConfigurationLoop()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var context = CreateContext();
        var debuggerHost = context.Services.GetRequiredService<DebuggerHost>();
        context.Services.ActivateDebuggerUi();
        await debuggerHost.StartAsync(ct);

        try
        {
            await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            var store = context.Services.GetRequiredService<IObservationState>();
            var focus = context.Services.GetRequiredService<FocusState>();
            var code = context.Render<CodeViewPane>();
            var values = context.Render<ValuesPane>();
            var configurations = context.Render<ObservationSetsPane>();
            var status = context.Render<StatusBarPane>();
            var surface = context.Render<OperationSurfacePane>();

            // 0) Start from zero configuration (only the heading of default, which always exists; the route is empty)
            Assert.Equal("0", configurations.Find("[data-pane-content=ObservationSets]").GetAttribute("data-row-count"));

            // The port of the observation server is shared, so the run of this test's own debuggee is selected by process id.
            RunState? run = null;
            RunProjectState? project = null;
            await TestWait.UntilAsync(
                () => (run = store.Runs.FirstOrDefault(candidate => candidate.ProcessId == debuggee.ProcessId)) is not null
                    && (project = run.Projects.FirstOrDefault(candidate => candidate.ProjectName == "WorkloadApp")) is not null,
                "run and WorkloadApp project appeared in the store",
                ct);

            var stableKey = project!.InstrumentationMap.ProjectStableKey;
            var (fileIndex, traceStatementId, traceLine) = FindStatement(project, "Program.cs", "var result = WorkloadLibrary");
            var (_, waitStatementId, waitLine) = FindStatement(project, "Program.cs", "Console.ReadLine()");
            await code.InvokeAsync(() => focus.SelectFile(run!.RunId, project.BuildId, fileIndex));

            // 1) Clicking gutter T sets a Tracepoint, and the binding comes back as bound
            code.WaitUntil(() => code.Find($"[data-line='{traceLine}'] [data-gutter='T']"));
            await BunitClicks.ClickAsync(code, $"[data-line='{traceLine}'] [data-gutter='T']");
            code.WaitUntil(
                () => Assert.Equal("bound", code.Find($"[data-line='{traceLine}'] [data-gutter='T']").GetAttribute("data-binding")));
            Assert.Equal(traceStatementId, focus.StatementId);

            // 2) An observation event on the debuggee side (TraceHit) sets the Latest Recorded Value, and the value appears in Values
            //    A screen operation cannot get the revision of the reply, so wait by the Applied Report until the debugger's revision after bound came back has taken effect, then send trace only once
            var observedProcess = await DebuggerAssertions.AssertProcessReceivedAsync(debuggerHost, debuggee.ProcessId);
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, debuggerHost.GetObservationConfiguration().Snapshot.Revision, ct);
            await debuggee.SendLineAsync(TestConstants.DebugeeCommands.Trace);
            await TestWait.UntilAsync(
                () => project.LatestRecordedValueOf(traceStatementId) is not null,
                "TraceHit for the tracepoint set from the gutter recorded",
                ct);
            values.WaitUntil(
                () =>
                {
                    Assert.Equal("recorded", values.Find("[data-pane-content=Values]").GetAttribute("data-values-state"));
                    Assert.NotEmpty(values.FindAll("[data-var-expr='payload']"));
                });

            // 3) Write an expression in the Inspect field of Values and `Watch` → it appears as a node from the Watch Expression from the next hit on
            values.Find("[data-inspect-input]").Input("payload");
            await BunitClicks.ClickAsync(values, "[data-watch-draft]");
            await TestWait.UntilAsync(
                () => store.ObservationConfiguration.Snapshot.Accepted.TryGetSet(ObservationSet.DefaultId)?.FindRow(stableKey, traceStatementId)?
                    .Expressions.Contains("payload") == true,
                "watch expression reached the observation configuration",
                ct);

            //    Wait by the Applied Report until the revision with the added expression has taken effect, then send trace only once
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, debuggerHost.GetObservationConfiguration().Snapshot.Revision, ct);
            await debuggee.SendLineAsync(TestConstants.DebugeeCommands.Trace);
            await TestWait.UntilAsync(
                () => project.LatestRecordedValueOf(traceStatementId)?.Hit.WatchExpressions.Any(variable => variable.Name == "payload") == true,
                "TraceHit with the watch expression reached the store",
                ct);
            values.WaitUntil(
                () => Assert.Equal("watch-expression", values.Find("[data-var-expr='payload']").GetAttribute("data-origin")));

            // 4) Clicking gutter W sets an indefinite WaitPoint, and the thread that reached the gate becomes held
            code.WaitUntil(() => code.Find($"[data-line='{waitLine}'] [data-gutter='W']"));
            await BunitClicks.ClickAsync(code, $"[data-line='{waitLine}'] [data-gutter='W']");
            await TestWait.UntilAsync(
                () => store.ObservationConfiguration.Snapshot.Accepted.TryGetSet(ObservationSet.DefaultId)?.FindRow(stableKey, waitStatementId) is not null,
                "wait row reached the observation configuration",
                ct);
            //    The slot places a finite wait; hold until released is chosen with `∞` in the length popover that follows.
            surface.WaitUntil(() => surface.Find("[data-wait-choice=infinite]"));
            await BunitClicks.ClickAsync(surface, "[data-wait-choice=infinite]");
            await TestWait.UntilAsync(
                () => store.ObservationConfiguration.Snapshot.Accepted.TryGetSet(ObservationSet.DefaultId)?.FindRow(stableKey, waitStatementId)?.Wait == Timeout.InfiniteTimeSpan,
                "wait row became indefinite in the observation configuration",
                ct);

            //    Wait by the Applied Report until the revision with the added wait row has taken effect, then send ping only once. The ReadLine waiting now started before the application, so it is not held;
            //    ping makes the loop go one iteration, and the thread is held on entering the next ReadLine statement
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, debuggerHost.GetObservationConfiguration().Snapshot.Revision, ct);
            await debuggee.SendLineAsync("ping");
            await TestWait.UntilAsync(() => project.Held.ContainsKey(waitStatementId), "WaitPoint gate entered", ct);
            code.WaitUntil(
                () => Assert.Equal("true", code.Find($"[data-stmt-id='{waitStatementId}']").GetAttribute("data-held")));
            status.WaitUntil(
                () => Assert.Equal("1", status.Find("[data-pane-content=Status]").GetAttribute("data-held-infinite")));

            // 5) The Observation Sets list shows the default set → the row that records values (expressions are folded into the row) → the wait row, in this order, and the wait row has the number of held threads.
            //    Deleting the wait row releases the held thread
            configurations.WaitUntil(
                () => Assert.Equal(
                    ["set", "row", "row"],
                    configurations.FindAll("[data-config-row]").Select(row => row.GetAttribute("data-config-kind"))));
            configurations.WaitUntil(
                () => Assert.Equal("1", configurations.Find($"[data-config-row][data-config-kind='row'][data-stmt-id='{waitStatementId}']").GetAttribute("data-held-infinite")));
            await BunitClicks.ClickAsync(configurations, $"[data-config-row][data-config-kind='row'][data-stmt-id='{waitStatementId}'] [data-config-action=more]");
            surface.WaitUntil(() => Assert.NotEmpty(surface.FindAll("[data-operation=removeWaitpoint]")));
            await BunitClicks.ClickAsync(surface, "[data-operation=removeWaitpoint]");

            code.WaitUntil(
                () => Assert.Null(code.Find($"[data-stmt-id='{waitStatementId}']").GetAttribute("data-held")));
            status.WaitUntil(
                () => Assert.Equal("0", status.Find("[data-pane-content=Status]").GetAttribute("data-held-infinite")));

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }

    private BunitContext CreateContext()
    {
        var context = new BunitContext();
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
        return context;
    }

    /// <summary>Looks up, from a file name and text in a line, the statement that starts on that line and the line number.</summary>
    private static (int FileIndex, int StatementId, int Line) FindStatement(RunProjectState project, string fileName, string lineText)
    {
        var files = project.InstrumentationMap.FileMappings;
        var fileIndex = Enumerable.Range(0, files.Count).Single(i => files[i].FileRelativePath.EndsWith(fileName, StringComparison.Ordinal));
        var lines = File.ReadAllLines(Path.Combine(project.ProjectRootPath, files[fileIndex].FileRelativePath));
        var lineNumber = Array.FindIndex(lines, line => line.Contains(lineText, StringComparison.Ordinal)) + 1;
        Assert.True(lineNumber > 0, $"'{lineText}' not found in {fileName}");

        var statements = project.InstrumentationMap.StatementMappings;
        var statementId = Enumerable.Range(0, statements.Count)
            .First(id => statements[id].FileId == fileIndex && statements[id].Span.StartLine == lineNumber);

        return (fileIndex, statementId, lineNumber);
    }
}
