using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Methods;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.State.Problems;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Methods;

/// <summary>Pins down the Methods pane with a stand-in for the store and the real renderer (bUnit). <c>MethodListProjectionTests</c> covers the rules of order and heat.</summary>
public sealed class MethodListPaneTests
{
    /// <summary>
    /// A method row is a place target, and right-click opens the menu of the method (go, `Copy name`) at the clicked point (there is no `⋯`). `Copy name` copies the full name, and
    /// `Filter Trace Log here` makes the method the Focus.
    /// </summary>
    [Fact]
    public void MethodRow_ShouldOpenItsMenuOnRightClick_AndCopyTheFullName()
    {
        using var context = CreateContext(out var store, out var focus);
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").WithMethod(0, "App.Worker.Run()", 0).WithMethod(0, "App.Worker.Step(int)", 1).Build();
        var buildId = run.Projects.Single().BuildId;
        store.Add(run);
        focus.SelectFile(run.RunId, buildId, 0);
        var cut = context.Render<MethodListPane>();
        var surface = context.Render<OperationSurfacePane>();

        var step = cut.Find("[data-method-index='1']");
        Assert.Equal("method", step.GetAttribute("data-op-target"));
        Assert.NotEmpty(step.QuerySelector(".heat-bar")!.GetAttribute("title")!);
        Assert.Empty(cut.FindAll("[data-config-action=more]"));
        step.ContextMenu(new MouseEventArgs { ClientX = 80, ClientY = 40 });
        Assert.Contains("left: 80px", surface.Find("[data-operation-menu]").GetAttribute("style"));
        Assert.Equal(["filterTraceLogHere", "copyName"], surface.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        surface.Find("[data-operation=copyName]").Click();
        Assert.Equal("App.Worker.Step(int)", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);

        cut.Find("[data-method-index='1']").ContextMenu(new MouseEventArgs { ClientX = 80, ClientY = 40 });
        surface.Find("[data-operation=filterTraceLogHere]").Click();
        Assert.Equal(((int?)0, (int?)1), (focus.FileIndex, focus.MethodIndex));
    }

    /// <summary>Only the problem of Methods (a request from Methods that did not succeed) is told in the notice bar above the list. Problems of other panes are not shown.</summary>
    [Fact]
    public void Band_ShouldShowOnlyTheMethodsProblem_AboveTheRows()
    {
        using var context = CreateContext(out var store, out var focus);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").WithMethod(0, "App.Worker.Run()", 0).Build();
        store.Add(run);
        focus.SelectFile(run.RunId, run.Projects.Single().BuildId, 0);
        var cut = context.Render<MethodListPane>();

        cut.InvokeAsync(() => problems.Report(RequestOrigin.Code, RequestProblem.RequestFailed));
        Assert.Empty(cut.FindAll("[data-notice]"));

        cut.InvokeAsync(() => problems.Report(RequestOrigin.Methods, RequestProblem.RequestFailed));
        cut.WaitForAssertion(() => Assert.Equal("requestFailed", cut.Find(".method-list > [data-notice]").GetAttribute("data-notice")), UnitTimeouts.Hang);
        Assert.NotEmpty(cut.FindAll("[data-method-index='0']"));

        cut.InvokeAsync(() => problems.Clear(RequestOrigin.Methods));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-notice]")), UnitTimeouts.Hang);
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }
}
