using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Integration.Inspect;

/// <summary>
/// Checks, all the way to a real debuggee, the path of opening a sequence with Inspect in Values: the element rows (elements of a dictionary that an expression cannot point to) and `Raw view`.
/// `Raw view` is an Inspect with an extent (`elements` 0) written, and goes through the Request Adapter → debuggee → response → tree rows.
/// </summary>
[Collection(DebuggeeIntegrationCollections.D)]
[Trait("Category", "Integration")]
public sealed class UiInspectSequenceE2ETests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-inspect-sequence-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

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
    public Task InspectingADictionary_ShouldListItsElements_AndReadTheRawViewWithNoElements() => WithValuesOfPayloadAsync(async values =>
    {
        // 1) Inspecting a dictionary lists its elements (the key cannot be written in an expression, so they become expressions that point by position). The `Raw view` group comes after the sequence
        await InspectAsync(values, "payload.Cells");
        values.WaitUntil(() =>
        {
            Assert.NotNull(values.Find("[data-var-expr='payload.Cells.ElementAt(0)']").GetAttribute("data-op-target"));
            Assert.Single(values.FindAll("[data-var-group=raw-view]"));
            Assert.Empty(values.FindAll("[data-var-group=sequence-status]"));
        });

        // 2) Opening `Raw view` reads now and shows the members of the sequence itself (`Count`)
        await BunitClicks.ClickAsync(values, "[data-var-group=raw-view] [data-row-action=expand]");
        values.WaitUntil(
            () => Assert.Equal(("live", "1"), (values.Find("[data-var-expr='payload.Cells.Count']").GetAttribute("data-source"), values.Find("[data-var-expr='payload.Cells.Count'] .var-summary").TextContent)));
    });

    [Fact]
    public Task ReadOnTheStatusRow_ShouldReadTheSequenceAgainWithThatManyElements() => WithValuesOfPayloadAsync(async values =>
    {
        // 1) For a list of 250, 100 are copied without asking, and the status row tells that there are more. The initial number in the field is the total count
        await InspectAsync(values, "payload.Collections.Numbers");
        values.WaitUntil(() =>
        {
            var status = values.Find("[data-var-group=sequence-status]");
            Assert.Equal(("taken", "100", "250"), (status.GetAttribute("data-sequence-status"), status.GetAttribute("data-sequence-shown"), status.GetAttribute("data-sequence-count")));
            Assert.Equal("250", values.Find("[data-sequence-count-input]").GetAttribute("value"));
        });

        // 2) Writing 3 in the field and pressing `Read` reads again with the first 3
        values.Find("[data-sequence-count-input]").Input("3");
        await BunitClicks.ClickAsync(values, "[data-row-action=read-elements]");
        values.WaitUntil(() =>
        {
            Assert.Equal("3", values.Find("[data-var-group=sequence-status]").GetAttribute("data-sequence-shown"));
            Assert.Equal("2", values.Find("[data-var-expr='payload.Collections.Numbers[2]'] .var-summary").TextContent);
            Assert.Empty(values.FindAll("[data-var-expr='payload.Collections.Numbers[3]']"));
        });
    });

    [Fact]
    public Task ReadOnASequenceWithoutCount_ShouldEnumerateItOnlyWhenAsked() => WithValuesOfPayloadAsync(async values =>
    {
        // 1) A sequence without a count is not walked without asking (there are no element rows, and the status row says "not enumerated")
        await InspectAsync(values, "payload.Collections.Evens");
        values.WaitUntil(() =>
        {
            Assert.Equal("notTaken", values.Find("[data-var-group=sequence-status]").GetAttribute("data-sequence-status"));
            Assert.Empty(values.FindAll("[data-var-expr='payload.Collections.Evens[0]']"));
        });

        // 2) Pressing `Read` enumerates only the number in the field (100). There are 125 even numbers, so there are more, and there is no index, so the elements become expressions that point by position
        await BunitClicks.ClickAsync(values, "[data-row-action=read-elements]");
        values.WaitUntil(() =>
        {
            var status = values.Find("[data-var-group=sequence-status]");
            Assert.Equal(("taken", "100", "true"), (status.GetAttribute("data-sequence-status"), status.GetAttribute("data-sequence-shown"), status.GetAttribute("data-sequence-more")));
            Assert.Equal("2", values.Find("[data-var-expr='payload.Collections.Evens.ElementAt(1)'] .var-summary").TextContent);
        });
    });

    private static async Task InspectAsync(IRenderedComponent<ValuesPane> values, string expression)
    {
        values.Find("[data-inspect-input]").Input(expression);
        await values.InvokeAsync(() => values.Find("[data-inspect-form]").SubmitAsync());
    }

    /// <summary>Creates Values with the Focus on a statement that has `payload` in Locals, with a real debuggee, and runs act.</summary>
    private async Task WithValuesOfPayloadAsync(Func<IRenderedComponent<ValuesPane>, Task> act)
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

            // 1) The port of the observation server is shared, so the run of this test's own debuggee is selected by process id. Place Tracepoints on all statements, and send trace once after they take effect
            RunState? run = null;
            RunProjectState? project = null;
            await TestWait.UntilAsync(
                () => (run = store.Runs.FirstOrDefault(candidate => candidate.ProcessId == debuggee.ProcessId)) is not null
                    && (project = run.Projects.FirstOrDefault(candidate => candidate.ProjectName == "WorkloadApp")) is not null,
                "run and WorkloadApp project appeared in the store",
                ct);
            var observedProcess = debuggerHost.GetProcesses().Single(process => process.RunId == run!.RunId);
            var revision = await DebuggeeScenario.EnableAllTracepointsAsync(debuggerHost, observedProcess.GetProject(project!.BuildId)!, ct);
            await DebuggerAssertions.WaitForObservationConfigurationAppliedAsync(debuggerHost, observedProcess, revision, ct);
            await debuggee.SendLineAsync(TestConstants.DebugeeCommands.Trace);

            // 2) When a hit of the statement that has `payload` in Locals (the statement after the one that created payload) is recorded, make that statement the Focus
            var (fileIndex, statementId) = DebuggeeScenario.FindStatement(project, "Program.cs", "var result = WorkloadLibrary");
            await TestWait.UntilAsync(() => project.LatestRecordedValueOf(statementId) is not null, "TraceHit of the statement after payload recorded", ct);
            var values = context.Render<ValuesPane>();
            await values.InvokeAsync(() =>
            {
                focus.SelectFile(run!.RunId, project.BuildId, fileIndex);
                focus.SelectStatement(statementId);
            });
            values.WaitUntil(() => Assert.NotEmpty(values.FindAll("[data-var-expr='payload']")));

            await act(values);

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }
}
