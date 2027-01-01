using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Operations;
using RealtimeDebugger.UI.Public;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.Components.Layout;
using RealtimeDebugger.UI.Components.Shared;
using RealtimeDebugger.UI.State.Arrangement;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using RealtimeDebugger.UI.Text;
using RealtimeDebugger.UI.State.Problems;

namespace RealtimeDebugger.Tests.Unit.UI.Layout;

/// <summary>
/// The behavior of the frame (layout). `DebuggerLayout` reads only the arrangement of the panes, so
/// it can be rendered without setting up the store or the Focus.
/// </summary>
public sealed class DebuggerLayoutTests
{
    private const string ScopePane = "[data-pane='Explorer']";
    private const string MethodsPane = "[data-pane='Methods']";

    private static readonly string[] BottomPanes = ["[data-pane='ObservationSets']", "[data-pane='TraceLog']"];

    /// <summary>
    /// Maximizing is a display that "shows one pane over the whole area", and the collapsed state has no meaning while maximized.
    /// If it stayed in effect, the result would be an empty screen with the body hidden and no expand button (the collapse operation is not shown while maximized),
    /// and there would be no way to see the content other than restoring.
    /// </summary>
    [Fact]
    public void MaximizingCollapsedPane_ShouldShowItsBody()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();

        Click(layout, "collapse", MethodsPane);
        Assert.Empty(layout.FindAll($"{MethodsPane} .pane-body"));

        Click(layout, "maximize", MethodsPane);

        Assert.NotEmpty(layout.FindAll($"{MethodsPane} .pane-body"));
    }

    /// <summary>After restoring, the collapsed state is as before (maximizing is not an operation that expands a collapsed pane).</summary>
    [Fact]
    public void RestoringMaximizedPane_ShouldReturnToCollapsed()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();

        Click(layout, "collapse", MethodsPane);
        Click(layout, "maximize", MethodsPane);
        Click(layout, "maximize", MethodsPane);

        Assert.Empty(layout.FindAll($"{MethodsPane} .pane-body"));
    }

    /// <summary>
    /// Maximizing / restoring does not recreate the pane components. Recreating them would return the scroll position and view options
    /// (such as the inline value mode of Code) to their initial values, and the place being viewed during a demo would be lost.
    /// Maximizing keeps the same render tree, and is done only by showing one pane over the whole area and hiding the others (style).
    /// </summary>
    [Fact]
    public void MaximizingAndRestoring_ShouldKeepPaneInstances()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();
        var before = layout.FindComponents<StubPane>().Select(pane => pane.Instance).ToList();

        Click(layout, "maximize");
        var whileMaximized = layout.FindComponents<StubPane>().Select(pane => pane.Instance).ToList();
        Assert.Equal(before, whileMaximized);
        Assert.Equal("inset:0", CellStyle(layout, ScopePane));
        Assert.Equal("display:none", CellStyle(layout, "[data-pane='Code']"));
        Assert.Equal("Explorer", layout.Find("[data-shell=root]").GetAttribute("data-maximized"));

        Click(layout, "maximize");
        var afterRestore = layout.FindComponents<StubPane>().Select(pane => pane.Instance).ToList();
        Assert.Equal(before, afterRestore);
        Assert.StartsWith("left:calc(", CellStyle(layout, ScopePane), StringComparison.Ordinal);
        Assert.StartsWith("left:calc(", CellStyle(layout, "[data-pane='Code']"), StringComparison.Ordinal);
        Assert.Null(layout.Find("[data-shell=root]").GetAttribute("data-maximized"));
    }

    /// <summary>
    /// In the bottom row, Observation Sets and Trace Log are side by side (not tabs). The height of only one of two side-by-side panes cannot be collapsed, so
    /// collapsing from either heading collapses both together, and they expand together. Maximizing is one pane at a time, and the other is hidden.
    /// </summary>
    [Fact]
    public void BottomRow_ShouldCollapseTogether_ButMaximizeOneByOne()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();
        string?[] Collapsed() => [.. BottomPanes.Select(pane => layout.Find(pane).GetAttribute("data-collapsed"))];

        Assert.Equal(["false", "false"], Collapsed());

        layout.Find($"{BottomPanes[1]} [data-pane-action='collapse']").Click();
        Assert.Equal(["true", "true"], Collapsed());
        Assert.Contains("height:calc(var(--pane-header-height) + 2px)", CellStyle(layout, BottomPanes[0]), StringComparison.Ordinal);

        layout.Find($"{BottomPanes[0]} [data-pane-action='collapse']").Click();
        Assert.Equal(["false", "false"], Collapsed());

        layout.Find($"{BottomPanes[0]} [data-pane-action='maximize']").Click();
        Assert.Equal("inset:0", CellStyle(layout, BottomPanes[0]));
        Assert.Equal("display:none", CellStyle(layout, BottomPanes[1]));
        Assert.Equal("display:none", CellStyle(layout, "[data-pane='Code']"));
    }

    /// <summary>The Timeline title says in its hover how to read the two tracks (the marks in the Timeline have no hover). Other titles have none.</summary>
    [Fact]
    public void TimelineTitle_ShouldSayHowToReadTheTracks()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();

        var title = Assert.Single(layout.FindAll(".pane-title[title]"));
        Assert.Equal("Timeline", title.Closest("[data-pane]")!.GetAttribute("data-pane"));
        Assert.NotEmpty(title.GetAttribute("title")!);
    }

    /// <summary>
    /// Only panes whose collapsing frees space have the collapse button. The button that also collapses the pane beside it says so (`Collapse row` / `Expand row`).
    /// </summary>
    [Fact]
    public void CollapseButton_ShouldBeOnlyWhereItFreesSpace_AndSayWhenItTakesTheRow()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();
        (string?, string?)[] Buttons() =>
            [.. layout.FindAll("[data-pane-action='collapse']").Select(button => (button.Closest("[data-pane]")!.GetAttribute("data-pane"), button.GetAttribute("title")))];

        Assert.Equal(
            [("Timeline", "Collapse"), ("Methods", "Collapse"), ("Screen", "Collapse"), ("ObservationSets", "Collapse row"), ("TraceLog", "Collapse row")],
            Buttons());

        Click(layout, "collapse", MethodsPane);
        Click(layout, "collapse", BottomPanes[0]);

        Assert.Equal(
            [("Timeline", "Collapse"), ("Methods", "Expand"), ("Screen", "Collapse"), ("ObservationSets", "Expand row"), ("TraceLog", "Expand row")],
            Buttons());
    }

    /// <summary>
    /// The toolbar and status bar are outside the arrangement (the outer frame of the window places them at the top and bottom). In the arrangement area, the declared panes are laid out flat
    /// (not nested, so that switching the arrangement does not recreate the panes). Moving a splitter changes only the size of its frame.
    /// </summary>
    [Fact]
    public async Task Area_ShouldHoldTheArrangedPanesFlat_AndBarsStayOutside()
    {
        using var context = CreateContext();
        var layout = context.Render<DebuggerLayout>();

        Assert.Equal("code", layout.Find("[data-shell=root]").GetAttribute("data-arrangement"));
        Assert.Equal(
            ["Timeline", "Explorer", "Methods", "Code", "Values", "Screen", "ObservationSets", "TraceLog"],
            layout.FindAll(".shell-area > .shell-cell > [data-pane]").Select(pane => pane.GetAttribute("data-pane")));
        Assert.Equal(
            ["Toolbar", "StatusBar"],
            layout.FindAll(".shell-bar > [data-pane]").Select(pane => pane.GetAttribute("data-pane")));
        Assert.Equal(7, layout.FindAll(".shell-area > .splitter").Count);
        Assert.Empty(layout.FindAll("[data-pane='Code'] [data-pane-action='collapse']"));

        // Move the splitter between the left column and the center 40 px to the right. Only the left column (initially 280 px) widens.
        // Splitters are listed in the order of the frame tree, so the first vertical one is it.
        var leftColumn = layout.FindComponents<SplitterHandle>().First(splitter => splitter.Instance.Orientation == SplitterOrientation.Vertical);
        await layout.InvokeAsync(() => leftColumn.Instance.OnDragDelta.InvokeAsync(40));

        Assert.Contains("min(320px", CellStyle(layout, ScopePane), StringComparison.Ordinal);
        Assert.Contains("min(320px", CellStyle(layout, "[data-pane='Methods']"), StringComparison.Ordinal);
    }

    /// <summary>
    /// Switching the arrangement: panes in both are not recreated (the same instance. The scroll position and view options remain).
    /// A pane in only one of them (Methods) disappears. Explorer is initially collapsed in the trace-centered arrangement.
    /// </summary>
    [Fact]
    public async Task SwitchingArrangement_ShouldKeepThePanesThatBothHave()
    {
        using var context = CreateContext();
        var state = context.Services.GetRequiredService<PaneArrangementState>();
        var layout = context.Render<DebuggerLayout>();
        StubPane Pane(PaneSlot slot) => layout.FindComponents<StubPane>().Single(pane => pane.Instance.Slot == slot).Instance;
        var (code, traceLog, values) = (Pane(PaneSlot.Code), Pane(PaneSlot.TraceLog), Pane(PaneSlot.Values));

        await layout.InvokeAsync(() => state.Select(PaneArrangements.Trace));

        Assert.Equal("trace", layout.Find("[data-shell=root]").GetAttribute("data-arrangement"));
        Assert.Same(code, Pane(PaneSlot.Code));
        Assert.Same(traceLog, Pane(PaneSlot.TraceLog));
        Assert.Same(values, Pane(PaneSlot.Values));
        Assert.Equal(
            ["Timeline", "Explorer", "Code", "Values", "Screen", "ObservationSets", "TraceLog"],
            layout.FindAll(".shell-area > .shell-cell > [data-pane]").Select(pane => pane.GetAttribute("data-pane")));
        Assert.Empty(layout.FindAll($"{ScopePane} .pane-body"));
        Assert.Empty(layout.FindAll("[data-pane='TraceLog'] [data-pane-action='collapse']"));

        await layout.InvokeAsync(() => state.Select(PaneArrangements.Code));

        Assert.Same(code, Pane(PaneSlot.Code));
        Assert.NotEmpty(layout.FindAll($"{ScopePane} .pane-body"));
        Assert.NotEmpty(layout.FindAll("[data-pane='Methods']"));
    }

    /// <summary>Sizes, collapsing, and maximizing are remembered per arrangement. After switching away and back, they are as before.</summary>
    [Fact]
    public async Task SwitchingArrangement_ShouldRememberSizesAndCollapse_PerArrangement()
    {
        using var context = CreateContext();
        var state = context.Services.GetRequiredService<PaneArrangementState>();
        var layout = context.Render<DebuggerLayout>();

        var leftColumn = layout.FindComponents<SplitterHandle>().First(splitter => splitter.Instance.Orientation == SplitterOrientation.Vertical);
        await layout.InvokeAsync(() => leftColumn.Instance.OnDragDelta.InvokeAsync(40));
        layout.Find("[data-pane='Methods'] [data-pane-action='collapse']").Click();

        await layout.InvokeAsync(() => state.Select(PaneArrangements.Trace));

        // The left column widened in the code-centered arrangement (320 px) does not affect the left column of the trace-centered one (340 px).
        Assert.Contains("min(340px", CellStyle(layout, ScopePane), StringComparison.Ordinal);
        Click(layout, "collapse");
        Assert.NotEmpty(layout.FindAll($"{ScopePane} .pane-body"));

        await layout.InvokeAsync(() => state.Select(PaneArrangements.Code));

        Assert.Contains("min(320px", CellStyle(layout, ScopePane), StringComparison.Ordinal);
        Assert.Empty(layout.FindAll("[data-pane='Methods'] .pane-body"));

        await layout.InvokeAsync(() => state.Select(PaneArrangements.Trace));

        Assert.NotEmpty(layout.FindAll($"{ScopePane} .pane-body"));
    }

    /// <summary>
    /// Only panes with something to choose (Code, Trace Log) have `⋯` (view options) in the heading. A click opens the view options popover of that pane at the clicked point.
    /// Esc closes it.
    /// </summary>
    [Fact]
    public void ViewOptions_ShouldOpenFromTheHeadingOfCodeAndTraceLogOnly()
    {
        using var context = CreateContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var layout = context.Render<DebuggerLayout>();

        Assert.Equal(
            ["Code", "TraceLog"],
            layout.FindAll("[data-pane-action='viewOptions']").Select(button => button.Closest("[data-pane]")!.GetAttribute("data-pane")));
        Assert.Empty(layout.FindAll("[data-view-options]"));

        layout.Find("[data-pane='TraceLog'] .pane-view-options").Click(new Microsoft.AspNetCore.Components.Web.MouseEventArgs { ClientX = 500, ClientY = 300 });

        var popover = layout.Find("[data-view-options]");
        Assert.Equal("traceLog", popover.GetAttribute("data-view-options"));
        Assert.Contains("left: 500px", popover.GetAttribute("style"));
        Assert.Equal(["columns"], layout.FindAll("[data-view-option]").Select(option => option.GetAttribute("data-view-option")));

        layout.Find("[data-view-options]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(layout.FindAll("[data-view-options]"));
    }

    private static string? CellStyle(IRenderedComponent<DebuggerLayout> layout, string pane) =>
        layout.Find(pane).ParentElement!.GetAttribute("style");

    private static void Click(IRenderedComponent<DebuggerLayout> layout, string action, string pane = ScopePane) =>
        layout.Find($"{pane} [data-pane-action='{action}']").Click();

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();

        // The layout places HoverTips, which loads its JS module. bUnit does not run JS, so the load is let through.
        context.JSInterop.SetupModule("./_content/RealtimeDebugger.UI/Components/Shared/HoverTips.razor.js").Mode = JSRuntimeMode.Loose;
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        // The frame renders one invisible pane (the rules of the Focus). A stand-in for the store reader and the Focus are enough for its dependencies (the observation stack is not set up).
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        context.Services.AddSingleton<IDebuggerRequests, StubDebuggerRequests>();
        context.Services.AddSingleton<ObjectOperations>();
        context.Services.AddSingleton<RequestProblems>();
        context.Services.AddSingleton<RealtimeDebugger.UI.State.View.ViewOptions>();
        context.Services.AddSingleton<PaneArrangementState>();

        // Real panes are not needed. To look only at the behavior of the frame, the definitions are replaced with light content for tests.
        context.Services.AddSingleton(new PaneCatalog(
            [.. Enum.GetValues<PaneSlot>().Select(slot => new PanePlacement(
                slot,
                typeof(StubPane),
                new Dictionary<string, object> { [nameof(StubPane.Slot)] = slot }))]));

        return context;
    }
}
