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

namespace RealtimeDebugger.Tests.Unit.UI.Code.Pane;

/// <summary>Builds the bUnit context of Code with one run (3 statements on 2 lines) in focus. Each test creates its own context.</summary>
internal static class CodeViewPaneGutterHarness
{
    public static readonly IReadOnlyList<string> SourceLines = ["a();", "b(); c();", "d();"];

    public static UiProjectStateBuilder Run(string projectStableKey = "src/App") =>
        new UiProjectStateBuilder()
            .WithProjectStableKey(projectStableKey)
            .WithFile("Program.cs")
            .WithStatement(0, startLine: 1, endLine: 1)                                   // statement 0: line 1
            .WithStatement(0, startLine: 2, endLine: 2, startColumn: 1, endColumn: 5)     // statement 1: first half of line 2
            .WithStatement(0, startLine: 2, endLine: 2, startColumn: 6, endColumn: 10);   // statement 2: second half of line 2

    public static RunProjectState Project(RunState run) => Assert.Single(run.Projects);

    public static ObservationConfigurationState StateOf(params ObservationSet[] sets) =>
        ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets(sets)));

    public static BunitContext CreateContext(
        out StubDebuggerRequests requests, out FocusState focus, out StubObservationState store, string projectStableKey = "src/App",
        Func<UiProjectStateBuilder, UiProjectStateBuilder>? configure = null)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<ISourceFileReader>(new StubSourceFileReader(SourceLines));
        context.Services.AddSingleton<SourceFileCache>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();

        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        requests = (StubDebuggerRequests)context.Services.GetRequiredService<IDebuggerRequests>();
        focus = context.Services.GetRequiredService<FocusState>();

        var run = (configure?.Invoke(Run(projectStableKey)) ?? Run(projectStableKey)).Build();
        store.Add(run);
        focus.SelectFile(run.RunId, Project(run).BuildId, fileIndex: 0);
        return context;
    }
}
