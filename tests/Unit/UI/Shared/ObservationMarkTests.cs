using Bunit;
using RealtimeDebugger.UI.Components.Shared;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>The grammar of observation marks: shape = kind, fill = state (coding-standards-ui.md「粒度と種類のアイコン」). Problem, waiting, and dim are state overlays on the base shape.</summary>
public sealed class ObservationMarkTests
{
    /// <summary>The kind and state are given in data-*, and the shape is determined by kind × state. Only value recording off (hollow) has a variant of the shape; problem uses the base shape (filled).</summary>
    [Theory]
    [InlineData(ObservationMarkKind.Trace, ObservationMarkState.On, "trace", "on", "#rtd-mark-trace")]
    [InlineData(ObservationMarkKind.Trace, ObservationMarkState.Off, "trace", "off", "#rtd-mark-trace-off")]
    [InlineData(ObservationMarkKind.Trace, ObservationMarkState.Problem, "trace", "problem", "#rtd-mark-trace")]
    [InlineData(ObservationMarkKind.WaitFinite, ObservationMarkState.On, "waitFinite", "on", "#rtd-mark-wait-finite")]
    [InlineData(ObservationMarkKind.WaitInfinite, ObservationMarkState.On, "waitInfinite", "on", "#rtd-mark-wait-infinite")]
    [InlineData(ObservationMarkKind.WaitInfinite, ObservationMarkState.Problem, "waitInfinite", "problem", "#rtd-mark-wait-infinite")]
    [InlineData(ObservationMarkKind.Expression, ObservationMarkState.On, "expression", "on", "#rtd-mark-expression")]
    [InlineData(ObservationMarkKind.Set, ObservationMarkState.On, "set", "on", "#rtd-icon-checklist")]
    [InlineData(ObservationMarkKind.Read, ObservationMarkState.On, "read", "on", "#rtd-icon-eye")]
    [InlineData(ObservationMarkKind.WaitFinite, ObservationMarkState.Off, "waitFinite", "off", "#rtd-mark-wait-finite")]
    public void Mark_ShouldSayKindByShape_AndStateByFill(ObservationMarkKind kind, ObservationMarkState state, string dataMark, string dataState, string symbol)
    {
        using var context = new BunitContext();

        var cut = context.Render<ObservationMark>(parameters => parameters.Add(p => p.Kind, kind).Add(p => p.State, state));

        var mark = cut.Find(".obs-mark");
        Assert.Equal((dataMark, dataState, symbol), (mark.GetAttribute("data-mark"), mark.GetAttribute("data-mark-state"), mark.QuerySelector("use")!.GetAttribute("href")));
    }

    /// <summary>The default of a mark that cannot be clicked is filled (the side of facts has no state). Not wrapped if there is no overlay.</summary>
    [Fact]
    public void Mark_ShouldBeFilled_ByDefault()
    {
        using var context = new BunitContext();

        var cut = context.Render<ObservationMark>(parameters => parameters.Add(p => p.Kind, ObservationMarkKind.Trace));

        Assert.Equal("on", cut.Find(".obs-mark").GetAttribute("data-mark-state"));
        Assert.Empty(cut.FindAll("[data-mark-overlay], [data-mark-dim]"));
    }

    /// <summary>Problem is an overlay of `!`, waiting is an overlay of a spinning mark (told before problem), and dim is the shade. All use the same overlay part, with the same form for every kind.</summary>
    [Theory]
    [InlineData(ObservationMarkState.Problem, false, false, "problem", null, "#rtd-mark-problem")]
    [InlineData(ObservationMarkState.Problem, true, false, "waiting", null, null)]
    [InlineData(ObservationMarkState.On, true, false, "waiting", null, null)]
    [InlineData(ObservationMarkState.Off, false, true, null, "true", null)]
    public void Mark_ShouldOverlayTheState_OnTheBaseShape(ObservationMarkState state, bool waiting, bool dim, string? overlay, string? dataDim, string? problemSymbol)
    {
        using var context = new BunitContext();

        var cut = context.Render<ObservationMark>(parameters => parameters
            .Add(p => p.Kind, ObservationMarkKind.WaitFinite)
            .Add(p => p.State, state)
            .Add(p => p.Waiting, waiting)
            .Add(p => p.Dim, dim));

        var root = cut.Find(".state-overlay");
        Assert.Equal((overlay, dataDim), (root.GetAttribute("data-mark-overlay"), root.GetAttribute("data-mark-dim")));
        Assert.Equal("#rtd-mark-wait-finite", root.QuerySelector(".obs-mark use")!.GetAttribute("href"));
        Assert.Equal(problemSymbol, root.QuerySelector(".state-overlay-problem use")?.GetAttribute("href"));
        Assert.Equal(waiting, root.QuerySelector("[data-pending-mark]") is not null);
    }
}
