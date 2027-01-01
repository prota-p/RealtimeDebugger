using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>Builds the bUnit context of the host of the operation popovers, places the intent, and opens the menu of a target. Each test creates its own context.</summary>
internal static class OperationSurfacePaneHarness
{
    public const string ProjectKey = "src/App";
    public static readonly Guid RunId = Guid.NewGuid();
    public static readonly Guid BuildId = Guid.NewGuid();
    public static readonly StatementOperationTarget Target = new(ProjectKey, 0, 0, new StatementPlace(RunId, BuildId, 3, "src/App/Program.cs", 12));

    public static void OpenOn(IRenderedComponent<OperationSurfacePane> cut, ObjectOperations operations, OperationTarget target)
    {
        cut.InvokeAsync(() => operations.OpenMenu(target, RequestOrigin.ObservationSets, 120, 40));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation-menu]")), UnitTimeouts.Hang);
    }

    // Place it in both the intent (the copy in the store) and the current row held by the request stand-in (the menu is made from the intent, and a rewrite applies to the current row).
    public static void Place(StubObservationState store, StubDebuggerRequests requests, ObservationSetRow row)
    {
        store.ObservationConfiguration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, AcceptedObservationConfiguration.FromSets([Default(row)])));
        requests.Rows[(ObservationSet.DefaultId, row.ProjectStableKey, row.StatementId)] = row;
    }

    // Places a run that has the Locals of statement 0, and returns the target that points to the statement.
    public static StatementOperationTarget WithLocals(StubObservationState store, params string[] locals)
    {
        var run = new UiProjectStateBuilder()
            .WithProjectStableKey(ProjectKey)
            .WithFile("Worker.cs")
            .WithStatement(fileIndex: 0, startLine: 4, endLine: 4, locals: locals)
            .Build();
        store.Add(run);
        return new StatementOperationTarget(ProjectKey, 0, 0, new StatementPlace(run.RunId, run.Projects.Single().BuildId, 0, "Worker.cs", 4));
    }

    public static BunitContext CreateContext(out StubDebuggerRequests requests, out ObjectOperations operations, out StubObservationState store)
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
        operations = context.Services.GetRequiredService<ObjectOperations>();
        return context;
    }
}
