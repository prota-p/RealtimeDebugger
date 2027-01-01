using RealtimeDebugger.UI.Arrangement;

namespace RealtimeDebugger.Tests.Unit.UI.Layout;

/// <summary>
/// The pure function that makes the placement (CSS style) from the declaration of an arrangement. It does not know the window size, so positions are given as expressions relative to the area.
/// </summary>
public sealed class PaneArrangementLayoutTests
{
    private const string Collapsed = "var(--pane-header-height) + 2px";

    private static readonly IReadOnlyDictionary<string, double> NoSizes = new Dictionary<string, double>();
    private static readonly IReadOnlySet<PaneSlot> NoneCollapsed = new HashSet<PaneSlot>();

    /// <summary>A frame split into rows: stacked in order from the first, and the rest takes the free space (never less than 0). Splitters are between the fixed children and the rest.</summary>
    [Fact]
    public void Compute_ShouldStackChildrenInOrder_AndGiveTheRestToOne()
    {
        var arrangement = new PaneArrangement("test", new SplitFrame(
            SplitAxis.Rows,
            [new PaneCell(PaneSlot.Timeline, 100), new PaneCell(PaneSlot.Code), new PaneCell(PaneSlot.TraceLog, 50)]));

        const string Rest = "max(0px, 100% - (100px + 50px + var(--splitter-size) + var(--splitter-size)))";

        var layout = PaneArrangementLayout.Compute(arrangement, NoSizes, NoneCollapsed, maximized: null);

        Assert.Equal(
            [
                (PaneSlot.Timeline, "left:calc(0px);top:calc(0px);width:calc(100%);height:calc(100px)"),
                (PaneSlot.Code, $"left:calc(0px);top:calc(0px + 100px + var(--splitter-size));width:calc(100%);height:calc({Rest})"),
                (PaneSlot.TraceLog, $"left:calc(0px);top:calc(0px + 100px + var(--splitter-size) + {Rest} + var(--splitter-size));width:calc(100%);height:calc(50px)"),
            ],
            layout.Panes.Select(pane => (pane.Slot, pane.Style)));
        Assert.Equal(
            [
                new PlacedSplitter("0/0", SplitAxis.Rows, "left:calc(0px);top:calc(0px + 100px);width:calc(100%);height:calc(var(--splitter-size))", 100, 1),
                new PlacedSplitter("0/2", SplitAxis.Rows, $"left:calc(0px);top:calc(0px + 100px + var(--splitter-size) + {Rest});width:calc(100%);height:calc(var(--splitter-size))", 50, -1),
            ],
            layout.Splitters);
    }

    /// <summary>Columns whose rest has a minimum: the fixed children take on the shortage of the area in the same ratio (the ratio is decided by the current sizes).</summary>
    [Fact]
    public void Compute_ShouldShrinkFixedColumnsProportionally_WhenTheRestHasAMinimum()
    {
        var arrangement = new PaneArrangement("test", new SplitFrame(
            SplitAxis.Columns,
            [new PaneCell(PaneSlot.Explorer, 100), new PaneCell(PaneSlot.Code), new PaneCell(PaneSlot.Values, 300)],
            restMinSize: 240));

        var layout = PaneArrangementLayout.Compute(arrangement, NoSizes, NoneCollapsed, maximized: null);
        var resized = PaneArrangementLayout.Compute(arrangement, new Dictionary<string, double> { ["0/0"] = 300 }, NoneCollapsed, maximized: null);

        Assert.Equal(
            "left:calc(0px);top:calc(0px);width:calc(max(0px, min(100px, (100% - 240px - var(--splitter-size) * 2) * 0.25)));height:calc(100%)",
            layout.Panes[0].Style);
        Assert.Contains("min(300px, (100% - 240px - var(--splitter-size) * 2) * 0.5)", resized.Panes[0].Style, StringComparison.Ordinal);
        Assert.Equal(300, resized.Splitters[0].Size);
    }

    /// <summary>The code-centered arrangement: the movable frames and their directions. The splitter below Timeline moves only from the height that hides the Plugin Track to the height where everything is visible.</summary>
    [Fact]
    public void Compute_ShouldPlaceTheCodeArrangement()
    {
        var layout = PaneArrangementLayout.Compute(PaneArrangements.Code, NoSizes, NoneCollapsed, maximized: null);

        Assert.Equal(
            [PaneSlot.Timeline, PaneSlot.Explorer, PaneSlot.Methods, PaneSlot.Code, PaneSlot.Values, PaneSlot.Screen, PaneSlot.ObservationSets, PaneSlot.TraceLog],
            layout.Panes.Select(pane => pane.Slot));
        Assert.Equal("left:calc(0px);top:calc(0px);width:calc(100%);height:calc(164px)", layout.Panes[0].Style);
        Assert.Equal(
            [
                (PaneSlot.Timeline, PaneCollapse.Alone),
                (PaneSlot.Explorer, PaneCollapse.None),
                (PaneSlot.Methods, PaneCollapse.Alone),
                (PaneSlot.Code, PaneCollapse.None),
                (PaneSlot.Values, PaneCollapse.None),
                (PaneSlot.Screen, PaneCollapse.Alone),
                (PaneSlot.ObservationSets, PaneCollapse.Row),
                (PaneSlot.TraceLog, PaneCollapse.Row),
            ],
            layout.Panes.Select(pane => (pane.Slot, pane.Collapse)));
        Assert.Equal((128.0, 164.0), (layout.Splitters[0].MinSize, layout.Splitters[0].MaxSize));
        Assert.Equal(
            [
                ("0/0", SplitAxis.Rows, 164.0, 1),
                ("0/1/0", SplitAxis.Columns, 280.0, 1),
                ("0/1/0/1", SplitAxis.Rows, 200.0, -1),
                ("0/1/2", SplitAxis.Columns, 320.0, -1),
                ("0/1/2/1", SplitAxis.Rows, 180.0, -1),
                ("0/2", SplitAxis.Rows, 200.0, -1),
                ("0/2/0", SplitAxis.Columns, 480.0, 1),
            ],
            layout.Splitters.Select(splitter => (splitter.FrameId, splitter.Axis, splitter.Size, splitter.Direction)).Order());
    }

    /// <summary>
    /// Collapsing: a fixed child of a frame split into rows becomes the height of the heading. If that child is a frame split into columns, only when all panes in it are collapsed.
    /// For a pane on the rest side, the placement does not change and only the content is hidden.
    /// </summary>
    [Fact]
    public void Compute_ShouldShrinkCollapsedRowFrames_ToTheHeaderHeight()
    {
        var open = PaneArrangementLayout.Compute(PaneArrangements.Code, NoSizes, NoneCollapsed, maximized: null);
        string StyleOf(PaneSlot slot, params PaneSlot[] collapsed) =>
            PaneArrangementLayout.Compute(PaneArrangements.Code, NoSizes, collapsed.ToHashSet(), maximized: null).Panes.Single(pane => pane.Slot == slot).Style;

        Assert.EndsWith($"height:calc({Collapsed})", StyleOf(PaneSlot.Methods, PaneSlot.Methods), StringComparison.Ordinal);
        Assert.EndsWith($"height:calc({Collapsed})", StyleOf(PaneSlot.Timeline, PaneSlot.Timeline), StringComparison.Ordinal);
        Assert.EndsWith($"height:calc({Collapsed})", StyleOf(PaneSlot.TraceLog, PaneSlot.ObservationSets, PaneSlot.TraceLog), StringComparison.Ordinal);
        Assert.EndsWith("height:calc(200px)", StyleOf(PaneSlot.TraceLog, PaneSlot.TraceLog), StringComparison.Ordinal);
        Assert.Equal(open.Panes.Single(pane => pane.Slot == PaneSlot.Explorer).Style, StyleOf(PaneSlot.Explorer, PaneSlot.Explorer));

        var collapsedExplorer = PaneArrangementLayout.Compute(PaneArrangements.Code, NoSizes, new HashSet<PaneSlot> { PaneSlot.Explorer }, maximized: null);
        Assert.Equal([PaneSlot.Explorer], collapsedExplorer.Panes.Where(pane => pane.IsCollapsed).Select(pane => pane.Slot));
    }

    /// <summary>Maximizing: shows that one pane over the whole area and hides the others (does not remove them). Its content is shown even if it is collapsed, and the collapse operation is not shown.</summary>
    [Fact]
    public void Compute_ShouldShowOnlyTheMaximizedPane_WithItsBody()
    {
        var layout = PaneArrangementLayout.Compute(
            PaneArrangements.Code, NoSizes, new HashSet<PaneSlot> { PaneSlot.Timeline, PaneSlot.Methods }, PaneSlot.Methods);

        Assert.Equal(8, layout.Panes.Count);
        var methods = layout.Panes.Single(pane => pane.Slot == PaneSlot.Methods);
        Assert.Equal(("inset:0", false, PaneCollapse.None), (methods.Style, methods.IsCollapsed, methods.Collapse));
        Assert.All(layout.Panes.Where(pane => pane.Slot != PaneSlot.Methods), pane => Assert.Equal("display:none", pane.Style));
        Assert.True(layout.Panes.Single(pane => pane.Slot == PaneSlot.Timeline).IsCollapsed);
    }

    /// <summary>A pane that starts collapsed has the button to expand it, in every built-in arrangement.</summary>
    [Fact]
    public void InitiallyCollapsed_ShouldBeCollapsible()
    {
        Assert.All(
            PaneArrangements.All,
            arrangement => Assert.All(PaneArrangementLayout.InitiallyCollapsed(arrangement), slot => Assert.NotEmpty(PaneArrangementLayout.CollapseGroup(arrangement, slot))));
    }

    /// <summary>Panes that collapse together: the 2 side-by-side panes of the bottom row go together. A vertically stacked fixed child collapses alone, and a pane on the rest side cannot be collapsed.</summary>
    [Fact]
    public void CollapseGroup_ShouldBeTheRowFrameThePaneSitsIn()
    {
        Assert.Equal([PaneSlot.ObservationSets, PaneSlot.TraceLog], PaneArrangementLayout.CollapseGroup(PaneArrangements.Code, PaneSlot.TraceLog));
        Assert.Equal([PaneSlot.ObservationSets, PaneSlot.TraceLog], PaneArrangementLayout.CollapseGroup(PaneArrangements.Code, PaneSlot.ObservationSets));
        Assert.Equal([PaneSlot.Methods], PaneArrangementLayout.CollapseGroup(PaneArrangements.Code, PaneSlot.Methods));
        Assert.Equal([PaneSlot.Timeline], PaneArrangementLayout.CollapseGroup(PaneArrangements.Code, PaneSlot.Timeline));
        Assert.Empty(PaneArrangementLayout.CollapseGroup(PaneArrangements.Code, PaneSlot.Explorer));
        Assert.Empty(PaneArrangementLayout.CollapseGroup(PaneArrangements.Code, PaneSlot.Toolbar));
    }

    /// <summary>
    /// The trace-centered arrangement: Explorer (initially collapsed) and the observation sets on the left, Trace Log in the center, and the app screen, Code, and Values on the right.
    /// Methods is not placed. Collapsing is not shown for the panes that take the rest: the observation sets, Trace Log, and Code.
    /// </summary>
    [Fact]
    public void Trace_ShouldPutTraceLogInTheCenter_WithExplorerInitiallyCollapsed()
    {
        Assert.Equal([PaneSlot.Explorer], PaneArrangementLayout.InitiallyCollapsed(PaneArrangements.Trace));
        Assert.Empty(PaneArrangementLayout.InitiallyCollapsed(PaneArrangements.Code));

        var layout = PaneArrangementLayout.Compute(
            PaneArrangements.Trace, NoSizes, PaneArrangementLayout.InitiallyCollapsed(PaneArrangements.Trace).ToHashSet(), maximized: null);
        string StyleOf(PaneSlot slot) => layout.Panes.Single(pane => pane.Slot == slot).Style;

        Assert.Equal(
            [PaneSlot.Timeline, PaneSlot.Explorer, PaneSlot.ObservationSets, PaneSlot.TraceLog, PaneSlot.Screen, PaneSlot.Code, PaneSlot.Values],
            layout.Panes.Select(pane => pane.Slot));
        Assert.Equal(
            [PaneSlot.ObservationSets, PaneSlot.TraceLog, PaneSlot.Code],
            layout.Panes.Where(pane => pane.Collapse == PaneCollapse.None).Select(pane => pane.Slot));
        Assert.DoesNotContain(layout.Panes, pane => pane.Collapse == PaneCollapse.Row);
        Assert.EndsWith($"height:calc({Collapsed})", StyleOf(PaneSlot.Explorer), StringComparison.Ordinal);
        Assert.Contains("min(340px", StyleOf(PaneSlot.ObservationSets), StringComparison.Ordinal);
        Assert.Contains("min(460px", StyleOf(PaneSlot.Code), StringComparison.Ordinal);
        Assert.EndsWith("height:calc(220px)", StyleOf(PaneSlot.Screen), StringComparison.Ordinal);
        Assert.EndsWith("height:calc(220px)", StyleOf(PaneSlot.Values), StringComparison.Ordinal);
    }

    /// <summary>Among the children of a split frame, exactly one takes the rest (with either 0 or 2, the sizes are not determined).</summary>
    [Fact]
    public void SplitFrame_ShouldRequireExactlyOneRestChild()
    {
        Assert.Throws<ArgumentException>(() => new SplitFrame(SplitAxis.Rows, [new PaneCell(PaneSlot.Code, 100), new PaneCell(PaneSlot.Values, 100)]));
        Assert.Throws<ArgumentException>(() => new SplitFrame(SplitAxis.Rows, [new PaneCell(PaneSlot.Code), new PaneCell(PaneSlot.Values)]));
    }
}
