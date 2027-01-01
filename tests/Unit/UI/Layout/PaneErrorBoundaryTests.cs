using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.Components.Layout;
using RealtimeDebugger.UI.Text;

namespace RealtimeDebugger.Tests.Unit.UI.Layout;

/// <summary>
/// Catching the render exceptions of one pane (PaneFrame wraps it. ToolbarPaneTests covers the Recordings list of the toolbar). Only the failed pane is replaced with the notice bar "could not render" and "render again",
/// and the other panes keep working. A failure the pane passed with DispatchExceptionAsync (a re-render by RenderScheduler) is caught in the same form.
/// </summary>
public sealed class PaneErrorBoundaryTests
{
    private static readonly PaneChromeLabels Labels = new("Collapse", "Expand", "Collapse row", "Expand row", "Maximize", "Restore", "View options");

    /// <summary>Only the pane that threw while rendering is replaced with the notice bar, and the pane next to it stays rendered. "Render again" recreates it.</summary>
    [Fact]
    public void RenderFailure_ShouldReplaceOnlyThatPane_AndRecoverOnRetry()
    {
        using var context = CreateContext();
        var failing = new FailSwitch { Fail = true };

        var cut = context.Render(builder =>
        {
            Frame(builder, 0, PaneSlot.Code, typeof(SwitchedPane), failing);
            Frame(builder, 10, PaneSlot.Values, typeof(SwitchedPane), new FailSwitch());
        });

        var code = cut.Find("[data-pane=Code]");
        Assert.NotNull(code.QuerySelector("[data-notice=renderFailed]"));
        Assert.Null(code.QuerySelector("[data-switched-pane]"));
        Assert.NotNull(cut.Find("[data-pane=Values]").QuerySelector("[data-switched-pane]"));
        Assert.Null(cut.Find("[data-pane=Values]").QuerySelector("[data-notice=renderFailed]"));

        failing.Fail = false;
        cut.Find("[data-pane=Code] [data-pane-action=rerender]").Click();

        Assert.NotNull(cut.Find("[data-pane=Code]").QuerySelector("[data-switched-pane]"));
        Assert.Empty(cut.FindAll("[data-notice=renderFailed]"));
    }

    /// <summary>A failure the pane passed after rendering (such as a re-render from the observation thread) also becomes the notice bar of that pane. Never stay silent with an old display.</summary>
    [Fact]
    public void DispatchedFailure_ShouldShowTheBand()
    {
        using var context = CreateContext();
        var cut = context.Render(builder => Frame(builder, 0, PaneSlot.Code, typeof(DispatchingPane), null));
        var pane = cut.FindComponent<DispatchingPane>();
        Assert.Empty(cut.FindAll("[data-notice=renderFailed]"));

        cut.InvokeAsync(() => pane.Instance.Fail());

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-pane=Code] [data-notice=renderFailed]")), UnitTimeouts.Hang);
    }

    /// <summary>When two parts of the pane throw in the same batch, the pane still shows the notice bar (it is not left empty).</summary>
    [Fact]
    public void TwoFailuresInOneBatch_ShouldStillShowTheBand()
    {
        using var context = CreateContext();

        var cut = context.Render(builder => Frame(builder, 0, PaneSlot.Code, typeof(TwoPartPane), new FailSwitch { Fail = true }));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-pane=Code] [data-notice=renderFailed]")), UnitTimeouts.Hang);
    }

    private static void Frame(RenderTreeBuilder builder, int seq, PaneSlot slot, Type pane, FailSwitch? failSwitch)
    {
        // Open a region per frame and make the sequence numbers inside literals (the numbers do not collide even if the same helper is called twice).
        builder.OpenRegion(seq);
        builder.OpenComponent<PaneFrame>(0);
        builder.AddComponentParameter(1, nameof(PaneFrame.Slot), slot);
        builder.AddComponentParameter(2, nameof(PaneFrame.Title), slot.ToString());
        builder.AddComponentParameter(3, nameof(PaneFrame.Labels), Labels);
        builder.AddComponentParameter(4, nameof(PaneFrame.ChildContent), (RenderFragment)(inner =>
        {
            inner.OpenComponent(0, pane);
            if (failSwitch is not null)
            {
                inner.AddComponentParameter(1, nameof(SwitchedPane.Switch), failSwitch);
            }

            inner.CloseComponent();
        }));
        builder.CloseComponent();
        builder.CloseRegion();
    }

    private static BunitContext CreateContext()
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IUiText, EnglishUiText>();
        return context;
    }

    public sealed class FailSwitch
    {
        public bool Fail { get; set; }
    }

    /// <summary>A pane that throws while rendering as long as the switch is set.</summary>
    public sealed class SwitchedPane : ComponentBase
    {
        [Parameter]
        public FailSwitch Switch { get; set; } = new();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (Switch.Fail)
            {
                throw new InvalidOperationException("render failed");
            }

            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-switched-pane", "true");
            builder.CloseElement();
        }
    }

    /// <summary>A pane with two parts, each of which throws while rendering as long as the switch is set.</summary>
    public sealed class TwoPartPane : ComponentBase
    {
        [Parameter]
        public FailSwitch Switch { get; set; } = new();

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            for (var part = 0; part < 2; part++)
            {
                builder.OpenComponent<SwitchedPane>(0);
                builder.AddComponentParameter(1, nameof(SwitchedPane.Switch), Switch);
                builder.CloseComponent();
            }
        }
    }

    /// <summary>A pane that passes a failure to the error boundary after rendering (in place of a re-render failure of RenderScheduler).</summary>
    public sealed class DispatchingPane : ComponentBase
    {
        public Task Fail() => DispatchExceptionAsync(new InvalidOperationException("rebuild failed"));

        protected override void BuildRenderTree(RenderTreeBuilder builder) => builder.AddContent(0, "ok");
    }
}
