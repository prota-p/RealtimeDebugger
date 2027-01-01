using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.ObservationConfiguration;

/// <summary>Builds the bUnit context, the run and the intent of the observation sets pane, and names the selectors of its items. Each test creates its own context.</summary>
internal static class ObservationSetsPaneHarness
{
    public const string ProjectKey = "src/App";
    public const string SetItem = "[data-config-kind=set]";
    public const string RowItem = "[data-config-kind=row]";
    public const string ScreenItem = $"[data-screenshot-project='{ProjectKey}']";

    public static UiProjectStateBuilder Run() =>
        new UiProjectStateBuilder()
            .WithProjectStableKey(ProjectKey)
            .WithFile("Program.cs")
            .WithStatement(0, startLine: 1, endLine: 1)
            .WithStatement(0, startLine: 2, endLine: 2);

    public static ObservationConfigurationState StateOf(params ObservationSet[] sets) =>
        StateOf(AcceptedObservationConfiguration.FromSets(sets));

    public static ObservationConfigurationState StateOf(AcceptedObservationConfiguration accepted) =>
        ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, accepted));

    public static BunitContext CreateContext(out StubDebuggerRequests requests, out FocusState focus, out StubObservationState store)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();

        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
