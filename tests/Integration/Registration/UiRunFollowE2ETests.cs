using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.Tests.Integration.Registration;

/// <summary>
/// Runs run following (ui/overview.md「システム起因の関心遷移」) through a restart of a real debuggee:
/// the first run becomes the Focus automatically → the Focus run ends → 1 new run with the same follow key appears → the Focus moves to the new run, the file is carried over by relative path, and the Explorer heading follows.
/// </summary>
/// <remarks>
/// The unit tests (<c>RunFollowPolicyTests</c>) own the rule itself. This checks the wiring "end notification → registration notification → back to the renderer → the Focus changes → the heading is rerendered".
/// The root of the window (DebuggerLayout) is not rendered, so the test directly renders the invisible pane.
/// </remarks>
[Collection(DebuggeeIntegrationCollections.A)]
[Trait("Category", "Integration")]
public sealed class UiRunFollowE2ETests
{
    private const string Header = "[data-explorer-run=focused] [data-scope-kind=run]";

    [Fact]
    public async Task RestartingDebuggee_ShouldMoveFocusAndExplorerHeader_ToTheSuccessorRun()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;

        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddRealtimeDebugger(options => options.Port = TestPorts.DebuggerServer);
        context.Services.AddDebuggerUi();
        context.Services.AddSingleton<ISourceFileReader, TestSourceFileReader>();

        var debuggerHost = context.Services.GetRequiredService<DebuggerHost>();
        context.Services.ActivateDebuggerUi();
        await debuggerHost.StartAsync(ct);

        try
        {
            // The root of the window (DebuggerLayout) is not rendered, so the test directly renders the invisible pane (the Focus rule).
            var policy = context.Render<RunFollowPolicyPane>();
            var explorer = context.Render<ScopeTreePane>();
            var focus = context.Services.GetRequiredService<FocusState>();

            // 1) The first run becomes the Focus automatically. Select a file
            var first = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();
            explorer.WaitUntil(() => Assert.Equal("true", explorer.Find(Header).GetAttribute("data-run-focused")));
            var firstRunId = Guid.Parse(explorer.Find(Header).GetAttribute("data-run-id")!);
            Assert.Equal(firstRunId, focus.RunId);
            // The connection notification comes before the project registration. Selecting a file needs the project, so wait for its registration.
            var store = context.Services.GetRequiredService<RealtimeDebugger.UI.State.Observation.SharedObservationState>();
            explorer.WaitUntil(() => Assert.NotEmpty(store.FindRun(firstRunId)!.Projects));
            var firstProject = store.FindRun(firstRunId)!.Projects.First();
            await explorer.InvokeAsync(() => focus.SelectFile(firstRunId, firstProject.BuildId, fileIndex: 0));

            // 2) End → the successor appears
            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(first);
            explorer.WaitUntil(() => Assert.Equal("false", explorer.Find(Header).GetAttribute("data-run-running")));

            await using var second = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();

            // 3) The Focus moves to the new run, the file is carried over, and the statement is cleared. The heading is the new run, and opening the list shows the previous run
            explorer.WaitUntil(
                () =>
                {
                    Assert.NotNull(focus.RunId);
                    Assert.NotEqual(firstRunId, focus.RunId);
                    Assert.Equal(0, focus.FileIndex);
                    Assert.Null(focus.StatementId);
                    Assert.Equal(focus.RunId.ToString(), explorer.Find(Header).GetAttribute("data-run-id"));
                });

            await BunitClicks.ClickAsync(explorer, "[data-explorer-run=focused] [data-scope-action=toggle]");
            explorer.WaitUntil(
                () =>
                {
                    var other = Assert.Single(explorer.FindAll("[data-explorer-run=other] [data-scope-kind=run]"));
                    Assert.Equal(firstRunId.ToString(), other.GetAttribute("data-run-id"));
                    Assert.Equal("false", other.GetAttribute("data-run-focused"));
                });

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(second);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }
}
