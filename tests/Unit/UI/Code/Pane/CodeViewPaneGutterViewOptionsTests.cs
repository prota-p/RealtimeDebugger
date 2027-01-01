using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.Display;
using RealtimeDebugger.UI.Components.Operations;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.State.View;
using RealtimeDebugger.UI.State.Problems;
using static RealtimeDebugger.Tests.Unit.UI.Code.Pane.CodeViewPaneGutterHarness;

namespace RealtimeDebugger.Tests.Unit.UI.Code.Pane;

/// <summary>The view options of Code (`Inline values` in the popover opened from `⋯` in the heading), and the notice bar for a failed request made from a menu (unit tests).</summary>
public sealed class CodeViewPaneGutterViewOptionsTests
{
    /// <summary>
    /// The expression values at the right of the line are decided by `Inline values` in the view options (`Off│On`, default On), and there is no bar inside the pane. Locals are not shown.
    /// Choosing in the popover re-renders the lines at once, and the popover stays open.
    /// </summary>
    [Fact]
    public void InlineValues_ShouldFollowTheViewOptions()
    {
        using var context = CreateContext(out _, out _, out _, configure: builder => builder
            .WithLatestHit(0, [new VariableNode("claims", "System.String", "\"a\"", VariableKind.String, [])], [new VariableNode("user.Name", "System.String", "\"Ann\"", VariableKind.String, [])]));
        var cut = context.Render<CodeViewPane>();
        var options = context.Render<ViewOptionsPane>();
        string?[] Shown() => [.. cut.FindAll("[data-line='1'] .inline-value .value-text").Select(value => value.TextContent)];

        Assert.Equal("on", cut.Find(".code-view").GetAttribute("data-inline-values-mode"));
        Assert.Equal(["\"Ann\""], Shown());

        context.Services.GetRequiredService<ViewOptions>().OpenChooser(PaneSlot.Code, 200, 10);
        options.WaitForAssertion(() => Assert.Equal("code", options.Find("[data-view-options]").GetAttribute("data-view-options")), UnitTimeouts.Hang);
        Assert.Equal(["off", "on"], options.FindAll("[data-view-option=inlineValues] [data-inline-values-option]").Select(option => option.GetAttribute("data-inline-values-option")));
        Assert.Empty(options.FindAll("[data-view-option=columns]"));
        Assert.All(options.FindAll("[data-inline-values-option]"), option => Assert.NotEmpty(option.GetAttribute("title")!));

        options.Find("[data-inline-values-option=off]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-line='1'] .inline-value")), UnitTimeouts.Hang);
        Assert.Equal("off", cut.Find(".code-view").GetAttribute("data-inline-values-mode"));
        Assert.NotEmpty(options.FindAll("[data-view-options]"));

        options.Find("[data-inline-values-option=on]").Click();
        cut.WaitForAssertion(() => Assert.Equal(["\"Ann\""], Shown()), UnitTimeouts.Hang);
    }

    /// <summary>If a request made from a menu of Code did not get through, the notice bar of Code (requestFailed) says so. It is not made a problem of another pane.</summary>
    [Fact]
    public void MenuRequest_ShouldShowTheFailureInTheCodeBand_WhenItThrows()
    {
        using var context = CreateContext(out var requests, out _, out _);
        requests.ObservationConfigurationHandler = _ => Task.FromException<ObservationConfigurationAcceptance>(new InvalidOperationException("boom"));
        var cut = context.Render<CodeViewPane>();
        var surface = context.Render<OperationSurfacePane>();

        cut.Find("[data-stmt-id='0']").ContextMenu();
        surface.Find("[data-operation=addTracepoint]").Click();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.Find("[data-notice='requestFailed']").TextContent), UnitTimeouts.Hang);
        Assert.Empty(surface.FindAll(".popover-card"));
        Assert.Null(context.Services.GetRequiredService<RequestProblems>().Of(RequestOrigin.Values));
    }
}
