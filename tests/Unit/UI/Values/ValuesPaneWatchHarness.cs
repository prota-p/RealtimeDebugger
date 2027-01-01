using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Values;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>Builds the bUnit context of Values with one hit that has the expression `order.Total`. Each test creates its own context.</summary>
internal static class ValuesPaneWatchHarness
{
    public static UiProjectStateBuilder OwnedTotal(UiProjectStateBuilder builder) =>
        builder.WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "order.Total"));

    /// <summary>After selecting the statement of the Focus, waits until the projection shows the value tree (there is coalescing of one cycle of the renderer).</summary>
    public static void WaitForTree(IRenderedComponent<ValuesPane> cut) =>
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-var-expr='order.Total']")), UnitTimeouts.Hang);

    public static ObservationConfigurationState StateOf(params ObservationSet[] sets) =>
        ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets(sets)));

    public static BunitContext CreateContext(
        out StubDebuggerRequests requests,
        out StubObservationState store,
        out FocusState focus,
        Func<UiProjectStateBuilder, UiProjectStateBuilder>? configure = null)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton(TimeProvider.System);
        context.Services.AddSingleton<RealtimeDebugger.UI.Operations.ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();

        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        focus = context.Services.GetRequiredService<FocusState>();

        var builder = new UiProjectStateBuilder()
            .WithProjectStableKey("src/App")
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4)
            .WithLatestHit(0, [], [new VariableNode("order.Total", "System.Decimal", "9.5", VariableKind.Primitive, [])]);

        var run = (configure?.Invoke(builder) ?? builder).Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, fileIndex: 0);
        return context;
    }
}
