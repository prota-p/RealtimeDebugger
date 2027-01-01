using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Harness.Debuggee;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Integration.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Methods;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;

namespace RealtimeDebugger.Tests.Integration.ObservationTick;

/// <summary>
/// Verifies in 1 test the path real debuggee → wire → DebuggerHost → Observation State Store → Projection → rendering.
/// Pins, in a setup where only the browser is missing, that the wiring and the pane linkage are connected.
/// </summary>
/// <remarks>
/// The tree display and the pane linkage can be observed in succession in the same single process session,
/// so they are pinned as a series of assertion blocks in 1 test without separate debuggee launches.
/// The `.rtd` root is placed in a temporary directory, and even the import of the Build Snapshot goes through real IO (the path by which Code reads "the code of that time").
/// </remarks>
[Collection(DebuggeeIntegrationCollections.A)]
[Trait("Category", "Integration")]
public sealed class UiLiveObservationE2ETests : IDisposable
{
    private readonly string _root =
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rtd-ui-e2e-" + Guid.NewGuid().ToString("N"))).FullName;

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
    public async Task RunningDebuggee_ShouldAppearInScopeTree_ThenSelectingFileShowsHeatedCode()
    {
        var ct = Xunit.TestContext.Current.CancellationToken;

        // DebuggerHost implements only IAsyncDisposable, so a synchronous Dispose cannot dispose the whole container.
        await using var context = new BunitContext();
        // The JS of Code that "brings the selected line into the visible range" exists only in a browser. A no-op is fine in bUnit (the effect is checked in the real environment tests).
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        // Places the `.rtd/` marker in the temporary root, and actually uses the import destination of the Build Snapshot (session/builds/).
        Directory.CreateDirectory(Path.Combine(_root, ".rtd", "config"));
        // Wires with the same 2 calls as the product host (AddRealtimeDebugger and AddDebuggerUi).
        context.Services.AddRealtimeDebugger(options =>
        {
            options.Port = TestPorts.DebuggerServer;
            options.RtdRootPath = _root;
        });
        context.Services.AddDebuggerUi();
        // Environment-dependent implementations are the responsibility of the host. The test plays that role.
        context.Services.AddSingleton<ISourceFileReader, TestSourceFileReader>();

        var debuggerHost = context.Services.GetRequiredService<DebuggerHost>();
        // The same order as the product host: finish subscribing before starting to listen (remarks of ActivateDebuggerUi).
        context.Services.ActivateDebuggerUi();
        await debuggerHost.StartAsync(ct);

        try
        {
            await using var debuggee = await DebuggeeLifecycleHelper.StartAndWaitForReadyAsync();

            // The root of the window (DebuggerLayout) is not rendered, so the test directly renders the invisible pane that selects the run (the Explorer tree is that of the run in Focus).
            context.Render<RunFollowPolicyPane>();
            var scope = context.Render<ScopeTreePane>();
            var code = context.Render<CodeViewPane>();
            var methods = context.Render<MethodListPane>();

            // The heat display disappears about 1 second after the last hit. WorkloadApp runs once at startup and then stops waiting for input,
            // so keep sending ping while looking, to make "it is heated" a fact that always becomes true eventually (ping goes through the loop in Program.cs).
            using var pings = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var pingTask = DebuggeeLifecycleHelper.SendCommandsUntilCancelledAsync(debuggee, "ping", pings.Token);
            try
            {
                // 1) The running file appears in the tree with heat. The row to press is decided within a render where the heat is visible
                //    (searching by heat at the time of pressing could find it cooled in between, because ping is delayed on a slow CI)
                var heatedFile = string.Empty;
                scope.WaitUntil(() =>
                {
                    var file = Assert.Single(HeatedFiles(scope).Take(1));
                    heatedFile = $"[data-scope-kind=file][data-build-id='{file.GetAttribute("data-build-id")}'][data-file-index='{file.GetAttribute("data-file-index")}']";
                });

                // 2) Selecting the file makes the Code pane follow and render the heated lines
                //    (the panes are not directly connected, and are linked only through FocusState).
                var focus = context.Services.GetRequiredService<FocusState>();
                await BunitClicks.ClickAsync(scope, heatedFile);
                Assert.NotNull(focus.FileIndex);

                // The hot segment pressed in 4) is chosen within a render where the heat is visible (searching after the wait ends could find it cooled in between)
                var statementId = 0;
                code.WaitUntil(
                    () =>
                    {
                        Assert.NotEmpty(code.FindAll("[data-line]").Where(line => Intensity(line) > 0));
                        var heatedSegment = code.FindAll("[data-stmt-id]").First(segment => Intensity(segment) > 0);
                        statementId = int.Parse(heatedSegment.GetAttribute("data-stmt-id")!);
                    });

                // 3) What is rendered is the Build Snapshot of the run ("the code of that time" imported at registration), and there is no drift
                var view = code.Find("[data-pane-content=Code]");
                Assert.Equal("snapshot", view.GetAttribute("data-source-authority"));
                Assert.Equal("none", view.GetAttribute("data-source-drift"));

                // 4) Heat is given per statement, and clicking a segment makes it the statement in Focus
                await BunitClicks.ClickAsync(code, $"[data-stmt-id='{statementId}']");

                code.WaitUntil(
                    () =>
                    {
                        Assert.Equal(statementId, focus.StatementId);
                        Assert.Equal("true", code.Find($"[data-stmt-id='{statementId}']").GetAttribute("data-selected"));
                    });

                // 5) Methods follows the file and lists the heated methods, and selecting a method makes it the Focus (method)
                var methodIndex = 0;
                methods.WaitUntil(
                    () =>
                    {
                        var heatedMethod = methods.FindAll("[data-method-index]").First(row => Intensity(row) > 0);
                        methodIndex = int.Parse(heatedMethod.GetAttribute("data-method-index")!);
                    });
                await BunitClicks.ClickAsync(methods, $"[data-method-index='{methodIndex}']");
                methods.WaitUntil(
                    () =>
                    {
                        Assert.Equal(methodIndex, focus.MethodIndex);
                        Assert.Null(focus.StatementId);
                        Assert.Equal("true", methods.Find($"[data-method-index='{methodIndex}']").GetAttribute("data-selected"));
                    });
            }
            finally
            {
                await pings.CancelAsync();
                await pingTask;
            }

            await DebuggeeLifecycleHelper.ShutdownGracefullyAsync(debuggee);
        }
        finally
        {
            await debuggerHost.StopAsync(ct);
        }
    }

    private static IReadOnlyList<AngleSharp.Dom.IElement> HeatedFiles(IRenderedComponent<ScopeTreePane> scope) =>
        [.. scope.FindAll("[data-scope-kind=file]").Where(node => Intensity(node) > 0)];

    private static int Intensity(AngleSharp.Dom.IElement element) =>
        int.TryParse(element.GetAttribute("data-intensity"), out var intensity) ? intensity : 0;
}
