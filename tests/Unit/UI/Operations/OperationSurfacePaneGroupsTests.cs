using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.Tests.Fixtures.Observation;
using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using static RealtimeDebugger.Tests.Fixtures.UI.StubDebuggerRequests;
using static RealtimeDebugger.Tests.Unit.UI.Operations.OperationSurfacePaneHarness;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Operations;

/// <summary>What a click in the menus of groups (observation set, `Screenshot`) and places (project, file, method) requests, how it moves the Focus, and the popover that follows.</summary>
public sealed class OperationSurfacePaneGroupsTests
{
    private static readonly ObservationSetOperationTarget Probe = new("probe");

    /// <summary>
    /// If the text is not shown where the menu was opened (from the `▾` list), `Rename…` and `Edit note…` edit in a nearby input filled with the current text. The name is requested only when changed, and committing the note empty deletes it.
    /// `Switch to this set` makes it the current set without confirmation.
    /// </summary>
    [Fact]
    public void Set_ShouldBeRenamedAndNotedInAPopover_AndSwitchedTo()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Default(), Set("probe") with { Name = "Probe", Note = "the order" }], ObservationSet.DefaultId));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, Probe);
        Assert.Equal(["Switch to this set", "Rename…", "Edit note…", "Delete set"], cut.FindAll("[data-operation]").Select(item => item.TextContent.Trim()));
        cut.Find("[data-operation=renameSet]").Click();
        Assert.Equal("Probe", cut.Find("[data-operation-input=renameSet] [data-operation-text]").GetAttribute("value"));
        cut.Find("[data-operation-text]").KeyDown("Enter");
        Assert.Empty(cut.FindAll("[data-operation-input]"));
        Assert.Empty(requests.ObservationConfigurationCalls);

        OpenOn(cut, operations, Probe);
        cut.Find("[data-operation=renameSet]").Click();
        cut.Find("[data-operation-text]").Input("Checkout");
        cut.Find("[data-operation-text]").KeyDown("Enter");

        OpenOn(cut, operations, Probe);
        cut.Find("[data-operation=editSetNote]").Click();
        Assert.Equal("the order", cut.Find("[data-operation-input=editSetNote] [data-operation-text]").GetAttribute("value"));
        cut.Find("[data-operation-text]").Input(" ");
        cut.Find("[data-operation-text]").KeyDown("Enter");

        OpenOn(cut, operations, Probe);
        cut.Find("[data-operation=switchToSet]").Click();

        cut.WaitForAssertion(() => Assert.Equal(
            [(ObservationConfigurationOperation.RenameSet, "probe", (string?)"Checkout", (string?)null), (ObservationConfigurationOperation.SetSetNote, "probe", null, null), (ObservationConfigurationOperation.SetCurrentSet, "probe", null, null)],
            requests.ObservationConfigurationCalls.Select(call => (call.Operation, call.SetId, call.Name, call.Note))), UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
    }

    /// <summary>If the place that opened the menu can edit the text in place (the heading), `Rename…` and `Edit note…` show no popover, and are passed to that place together with what to edit (the operation kind).</summary>
    [Fact]
    public void Set_ShouldBeEditedInPlace_WhenTheOpenerShowsItsText()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe")], "probe"));
        var edited = new List<(OperationTarget, OperationKind)>();
        var cut = context.Render<OperationSurfacePane>();

        foreach (var operation in new[] { "renameSet", "editSetNote" })
        {
            cut.InvokeAsync(() => operations.OpenMenu(Probe, RequestOrigin.ObservationSets, 120, 40, (target, kind) => { edited.Add((target, kind)); return true; }));
            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation-menu]")), UnitTimeouts.Hang);
            cut.Find($"[data-operation={operation}]").Click();
        }

        Assert.Equal([(Probe, OperationKind.RenameSet), (Probe, OperationKind.EditSetNote)], edited.Select(edit => ((ObservationSetOperationTarget)edit.Item1, edit.Item2)));
        Assert.Empty(cut.FindAll("[data-operation-input]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>`Delete set` of a set with rows has the danger mark, and deletes after a confirmation that tells the number of rows. An empty set is deleted without confirmation.</summary>
    [Fact]
    public void DeleteSet_ShouldConfirmWithTheRowCount_OnlyWhenTheSetHasRows()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Set("probe", Row(ProjectKey, 0), Row(ProjectKey, 1)), Set("empty")], "probe"));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, Probe);
        Assert.Equal("true", cut.Find("[data-operation=deleteSet]").GetAttribute("data-danger"));
        cut.Find("[data-operation=deleteSet]").Click();
        Assert.Equal("Remove the set 'probe' with 2 rows? This cannot be undone.", cut.Find("[data-operation-confirm=deleteSet] .operation-message").TextContent.Trim());
        Assert.Empty(requests.ObservationConfigurationCalls);
        cut.Find("[data-operation-confirm-choice=remove]").Click();
        cut.WaitForAssertion(() => Assert.Equal((ObservationConfigurationOperation.RemoveSet, "probe"), (Assert.Single(requests.ObservationConfigurationCalls).Operation, requests.ObservationConfigurationCalls[0].SetId)), UnitTimeouts.Hang);

        OpenOn(cut, operations, new ObservationSetOperationTarget("empty"));
        Assert.Null(cut.Find("[data-operation=deleteSet]").GetAttribute("data-danger"));
        cut.Find("[data-operation=deleteSet]").Click();
        Assert.Empty(cut.FindAll("[data-operation-confirm]"));
        cut.WaitForAssertion(() => Assert.Equal("empty", requests.ObservationConfigurationCalls[^1].SetId), UnitTimeouts.Hang);
    }

    /// <summary>`Remove` of a `Screenshot` removes it without confirmation (the destination is the project). `Target…` opens the dialog for choosing the target, filled with the current target.</summary>
    [Fact]
    public void Screenshot_ShouldBeRemovedAtOnce_AndRetargetedInTheDialog()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop)));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, new ScreenshotOperationTarget(ProjectKey));
        Assert.Equal(["Target…", "Remove"], cut.FindAll("[data-operation]").Select(item => item.TextContent.Trim()));
        cut.Find("[data-operation=screenshotTarget]").Click();
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
        Assert.Equal("true", cut.Find("[data-screenshot-dialog] [data-screenshot-target-option=desktop]").GetAttribute("data-selected"));
        cut.Find("[data-screenshot-dialog]").Click();
        Assert.Empty(cut.FindAll("[data-screenshot-dialog]"));

        OpenOn(cut, operations, new ScreenshotOperationTarget(ProjectKey));
        cut.Find("[data-operation=removeScreenshot]").Click();
        Assert.Empty(cut.FindAll("[data-operation-confirm]"));
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.RemoveScreenshot, ProjectKey), (call.Operation, call.ProjectStableKey));
        }, UnitTimeouts.Hang);
    }

    /// <summary>
    /// If the project has a `Screenshot`, the menu has the sections project (Project mark + name) and `Screenshot` (camera + name). If not, 1 section, and `Add screenshot…` opens the dialog for capturing the project.
    /// `Copy path` copies the folder of the project.
    /// </summary>
    [Fact]
    public void ProjectMenu_ShouldShowTheScreenshotSection_AndAddOneThroughTheDialog()
    {
        using var context = CreateContext(out _, out var operations, out var store);
        var project = new ProjectPlaceOperationTarget(RunId, BuildId, "App", ProjectKey, @"C:\repo\src\App");
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop)));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, project);
        Assert.Equal(["project", "screenshot"], cut.FindAll("[data-operation-section]").Select(section => section.GetAttribute("data-operation-section")));
        Assert.Equal(["App", "Screenshot"], cut.FindAll("[data-operation-section-heading]").Select(heading => heading.TextContent.Trim()));
        Assert.Equal(["filterTraceLogHere", "copyPath", "screenshotTarget", "removeScreenshot"], cut.FindAll("[data-operation]").Select(item => item.GetAttribute("data-operation")));
        cut.Find("[data-operation=copyPath]").Click();
        Assert.Equal(@"C:\repo\src\App", Assert.Single(context.JSInterop.Invocations["navigator.clipboard.writeText"]).Arguments[0]);

        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.Empty);
        OpenOn(cut, operations, project);
        Assert.Empty(cut.FindAll("[data-operation-section-heading]"));
        cut.Find("[data-operation=addScreenshot]").Click();
        Assert.Equal($"Capture {ProjectKey}", cut.Find("[data-screenshot-dialog] [data-screenshot-dialog-heading]").TextContent.Trim());
        Assert.Equal("true", cut.Find("[data-screenshot-dialog] [data-screenshot-target-option=process]").GetAttribute("data-selected"));
    }

    /// <summary>
    /// `Filter Trace Log here` of a place makes the place the Focus, and asks Trace Log to narrow down to that depth (project = to the project, file = to the file, method = to the method).
    /// `Copy path` of a file copies the relative path within the project, and `Copy name` of a method copies the full name.
    /// </summary>
    [Fact]
    public void Places_ShouldMoveTheFocus_NarrowTheTraceLogToTheirDepth_AndCopy()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var focus = context.Services.GetRequiredService<FocusState>();
        var narrowed = new List<TraceLogPlaceDepth>();
        operations.TraceLogNarrowRequested += narrowed.Add;
        var cut = context.Render<OperationSurfacePane>();
        var file = new FilePlaceOperationTarget(RunId, BuildId, 3, "Util/Calculator.cs");
        var method = new MethodPlaceOperationTarget(RunId, BuildId, 3, 2, "Calculator.Add(int, int)");

        OpenOn(cut, operations, method);
        cut.Find("[data-operation=filterTraceLogHere]").Click();
        Assert.Equal((RunId, BuildId, (int?)3, (int?)2), (focus.RunId, focus.BuildId, focus.FileIndex, focus.MethodIndex));

        OpenOn(cut, operations, file);
        cut.Find("[data-operation=filterTraceLogHere]").Click();
        Assert.Equal(((int?)3, (int?)null), (focus.FileIndex, focus.MethodIndex));

        OpenOn(cut, operations, new ProjectPlaceOperationTarget(RunId, BuildId, "App", ProjectKey, "C:/repo/src/App"));
        cut.Find("[data-operation=filterTraceLogHere]").Click();
        Assert.Equal((BuildId, (int?)null), (focus.BuildId, focus.FileIndex));
        Assert.Equal([TraceLogPlaceDepth.Method, TraceLogPlaceDepth.File, TraceLogPlaceDepth.Project], narrowed);

        OpenOn(cut, operations, file);
        cut.Find("[data-operation=copyPath]").Click();
        OpenOn(cut, operations, method);
        cut.Find("[data-operation=copyName]").Click();
        Assert.Equal(["Util/Calculator.cs", "Calculator.Add(int, int)"], context.JSInterop.Invocations["navigator.clipboard.writeText"].Select(call => call.Arguments[0]));
        Assert.Empty(cut.FindAll("[data-operation-menu]"));
        Assert.Empty(requests.ObservationConfigurationCalls);
    }

    /// <summary>If a request to a group did not get through (an exception), it becomes a problem of the pane that opened the menu (no popover is shown). While waiting for the reply, the target is pending (never requested twice).</summary>
    [Fact]
    public void GroupRequest_ShouldMarkTheTargetPending_AndGiveTheFailureToTheOpeningPane_WhenItThrows()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        var pending = new TaskCompletionSource<ObservationConfigurationAcceptance>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.ObservationConfigurationHandler = _ => pending.Task;
        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.FromSets([Default(), Set("probe")], ObservationSet.DefaultId));
        var cut = context.Render<OperationSurfacePane>();

        OpenOn(cut, operations, Probe);
        cut.Find("[data-operation=switchToSet]").Click();
        cut.WaitForAssertion(() => Assert.True(operations.IsPending(Probe)), UnitTimeouts.Hang);
        cut.InvokeAsync(() => operations.RunAsync(Probe, OperationKind.SwitchToSet, RequestOrigin.ObservationSets, 120, 40));
        Assert.Single(requests.ObservationConfigurationCalls);

        pending.SetException(new InvalidOperationException("boom"));
        cut.WaitForAssertion(() =>
        {
            Assert.False(operations.IsPending(Probe));
            Assert.Equal(RequestProblem.RequestFailed, problems.Of(RequestOrigin.ObservationSets));
        }, UnitTimeouts.Hang);
        Assert.Empty(cut.FindAll(".popover-card"));
    }

    /// <summary>If a request from the target dialog opened with `Add screenshot…` of Explorer did not get through, it becomes a problem of Explorer, which opened the dialog.</summary>
    [Fact]
    public void ScreenshotDialog_ShouldGiveTheFailureToThePaneThatOpenedIt()
    {
        using var context = CreateContext(out var requests, out var operations, out _);
        var problems = context.Services.GetRequiredService<RequestProblems>();
        requests.ObservationConfigurationHandler = _ => Task.FromException<ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var cut = context.Render<OperationSurfacePane>();
        var project = new ProjectPlaceOperationTarget(RunId, BuildId, "App", ProjectKey, "C:/src/App");

        cut.InvokeAsync(() => operations.OpenMenu(project, RequestOrigin.Explorer, 120, 40));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-operation=addScreenshot]")), UnitTimeouts.Hang);
        cut.Find("[data-operation=addScreenshot]").Click();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-screenshot-dialog]")), UnitTimeouts.Hang);
        cut.Find("[data-screenshot-target-option=desktop]").Click();
        cut.Find("[data-screenshot-use]").Click();

        cut.WaitForAssertion(() => Assert.Equal(RequestProblem.RequestFailed, problems.Of(RequestOrigin.Explorer)), UnitTimeouts.Hang);
        Assert.Null(problems.Of(RequestOrigin.ObservationSets));
    }

    /// <summary>
    /// The last kind in the dialog for choosing the target is `none` (do not capture). While it is selected, no preview is captured, and `Use` is clickable.
    /// `Use` removes an existing `Screenshot` (the same request as `Remove` in the menu), and closes without a request if there is none.
    /// </summary>
    [Fact]
    public void ScreenshotDialog_None_ShouldRemoveTheExistingScreenshot_OrJustClose()
    {
        using var context = CreateContext(out var requests, out var operations, out var store);
        store.ObservationConfiguration = StateOf(ObservationConfigurationTestData.Screenshots(new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop)));
        var cut = context.Render<OperationSurfacePane>();

        cut.InvokeAsync(() => operations.OpenScreenshot(ProjectKey, RequestOrigin.ObservationSets));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-screenshot-dialog]")), UnitTimeouts.Hang);
        Assert.Equal(["process", "window", "desktop", "none"], cut.FindAll("[data-screenshot-target-option]").Select(option => option.GetAttribute("data-screenshot-target-option")));
        var previews = requests.PreviewCalls.Count;
        cut.Find("[data-screenshot-target-option=none]").Click();
        Assert.Equal("true", cut.Find("[data-screenshot-target-option=none]").GetAttribute("data-selected"));
        Assert.Equal("none", cut.Find("[data-screenshot-preview]").GetAttribute("data-screenshot-preview"));
        Assert.Equal(previews, requests.PreviewCalls.Count);
        Assert.False(cut.Find("[data-screenshot-use]").HasAttribute("disabled"));
        cut.Find("[data-screenshot-use]").Click();
        cut.WaitForAssertion(() =>
        {
            var call = Assert.Single(requests.ObservationConfigurationCalls);
            Assert.Equal((ObservationConfigurationOperation.RemoveScreenshot, ProjectKey), (call.Operation, call.ProjectStableKey));
            Assert.Empty(cut.FindAll("[data-screenshot-dialog]"));
        }, UnitTimeouts.Hang);

        store.ObservationConfiguration = StateOf(AcceptedObservationConfiguration.Empty);
        cut.InvokeAsync(() => operations.OpenScreenshot(ProjectKey, RequestOrigin.ObservationSets));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-screenshot-dialog]")), UnitTimeouts.Hang);
        cut.Find("[data-screenshot-target-option=none]").Click();
        cut.Find("[data-screenshot-use]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-screenshot-dialog]")), UnitTimeouts.Hang);
        Assert.Single(requests.ObservationConfigurationCalls);
    }

    private static ObservationConfigurationState StateOf(AcceptedObservationConfiguration accepted) =>
        ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(1, accepted));
}
