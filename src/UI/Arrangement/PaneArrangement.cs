namespace RealtimeDebugger.UI.Arrangement;

/// <summary>
/// Declaration of a Pane Arrangement (name + tree of frames). The Layout reads it and places panes in the area between the toolbar and the status bar.
/// Holding the composition as data instead of baking it into code is the premise for switching arrangements and for future multi-window support (partial windows).
/// </summary>
internal sealed record PaneArrangement(string Name, ArrangementFrame Root);

/// <summary>Split direction. Rows = split into rows from top to bottom, Columns = split into columns from left to right.</summary>
internal enum SplitAxis
{
    Rows,
    Columns,
}

/// <summary>
/// Frame of an arrangement. <see cref="Size"/> is the initial size (px) in the direction the parent splits, and null means "all the rest" (only one among the children of a split frame).
/// No splitter is shown for a fixed frame whose <see cref="IsResizable"/> is false.
/// </summary>
internal abstract record ArrangementFrame(double? Size, bool IsResizable);

/// <summary>
/// Frame that places one pane. If <see cref="IsInitiallyCollapsed"/>, the pane is initially shown collapsed
/// (only for a pane that can be collapsed; see <see cref="PaneCollapse"/>. Otherwise there is no button to expand it).
/// </summary>
internal sealed record PaneCell(
    PaneSlot Slot,
    double? Size = null,
    bool IsResizable = true,
    bool IsInitiallyCollapsed = false,
    double? MinSize = null,
    double? MaxSize = null)
    : ArrangementFrame(Size, IsResizable);

/// <summary>
/// Frame that splits into rows or columns. <see cref="RestMinSize"/> is the lower limit (px) of the child that takes the rest; when the area is too small, the lower limit is kept by shrinking the fixed children by the same ratio.
/// </summary>
internal sealed record SplitFrame : ArrangementFrame
{
    public SplitFrame(SplitAxis axis, IReadOnlyList<ArrangementFrame> children, double? size = null, double restMinSize = 0)
        : base(size, IsResizable: true)
    {
        if (children.Count(child => child.Size is null) != 1)
        {
            throw new ArgumentException("A split frame needs exactly one child that takes the rest.", nameof(children));
        }

        Axis = axis;
        Children = children;
        RestMinSize = restMinSize;
    }

    public SplitAxis Axis { get; }

    public IReadOnlyList<ArrangementFrame> Children { get; }

    public double RestMinSize { get; }
}
