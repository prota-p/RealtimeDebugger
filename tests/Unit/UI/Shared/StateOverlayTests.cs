using Bunit;
using Microsoft.AspNetCore.Components;
using RealtimeDebugger.UI.Components.Shared;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>The state overlay (coding-standards-ui.md「粒度と種類のアイコン」): wraps the mark of the target and overlays the state in the same form. If no mark is passed, only `!` in the place of the mark.</summary>
public sealed class StateOverlayTests
{
    private static readonly RenderFragment Camera = builder =>
    {
        builder.OpenComponent<Icon>(0);
        builder.AddComponentParameter(1, nameof(Icon.Name), IconName.Camera);
        builder.CloseComponent();
    };

    /// <summary>Problem keeps the mark of the target and puts one `!` over it. The hover and the data-* of the placing side pass through, and Label is what is read aloud.</summary>
    [Fact]
    public void Problem_ShouldKeepTheMark_AndOverlayTheExclamation()
    {
        using var context = new BunitContext();

        var cut = context.Render<StateOverlay>(parameters => parameters
            .Add(p => p.Overlay, StateOverlayKind.Problem)
            .Add(p => p.Label, "unbound")
            .Add(p => p.ChildContent, Camera)
            .AddUnmatched("title", "reason")
            .AddUnmatched("data-probe", "x"));

        var root = cut.Find(".state-overlay");
        Assert.Equal(("problem", null, "reason", "x"), (root.GetAttribute("data-mark-overlay"), root.GetAttribute("data-mark-dim"), root.GetAttribute("title"), root.GetAttribute("data-probe")));
        Assert.Equal(("img", "unbound"), (root.GetAttribute("role"), root.GetAttribute("aria-label")));
        Assert.Equal("#rtd-icon-camera", root.QuerySelector(".state-overlay-mark use")!.GetAttribute("href"));
        Assert.Equal("#rtd-mark-problem", Assert.Single(root.QuerySelectorAll(".state-overlay-problem use")).GetAttribute("href"));
        Assert.Empty(cut.FindAll("[data-pending-mark]"));
    }

    /// <summary>Waiting overlays a spinning mark, and dim is the shade of the mark (data-mark-dim). Neither shows `!`.</summary>
    [Fact]
    public void WaitingAndDim_ShouldNotSayProblem()
    {
        using var context = new BunitContext();

        var cut = context.Render<StateOverlay>(parameters => parameters
            .Add(p => p.Overlay, StateOverlayKind.Waiting)
            .Add(p => p.Dim, true)
            .Add(p => p.ChildContent, Camera));

        var root = cut.Find(".state-overlay");
        Assert.Equal(("waiting", "true"), (root.GetAttribute("data-mark-overlay"), root.GetAttribute("data-mark-dim")));
        Assert.NotNull(root.QuerySelector("[data-pending-mark]"));
        Assert.Empty(cut.FindAll(".state-overlay-problem"));
        Assert.Null(root.GetAttribute("role"));
    }

    /// <summary>Where no mark is passed (notice bars, Recordings rows, Trace Log nodes), only the same `!` in the place of the mark.</summary>
    [Fact]
    public void WithoutAMark_ShouldPlaceTheSameExclamationAlone()
    {
        using var context = new BunitContext();

        var cut = context.Render<StateOverlay>();

        var root = cut.Find(".state-overlay");
        Assert.Equal("problem", root.GetAttribute("data-mark-overlay"));
        Assert.Empty(cut.FindAll(".state-overlay-mark"));
        Assert.Equal("#rtd-mark-problem", root.QuerySelector(".state-overlay-problem use")!.GetAttribute("href"));
    }
}
