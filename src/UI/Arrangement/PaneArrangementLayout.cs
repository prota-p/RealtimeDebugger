using System.Globalization;

namespace RealtimeDebugger.UI.Arrangement;

/// <summary>Positions (CSS style) of the panes and splitters within the area of the arrangement.</summary>
internal sealed record ArrangementLayout(IReadOnlyList<PlacedPane> Panes, IReadOnlyList<PlacedSplitter> Splitters);

/// <summary>Position of one pane. <see cref="IsCollapsed"/> is whether to hide the contents (the one maximized pane is not hidden).</summary>
internal sealed record PlacedPane(PaneSlot Slot, string Style, bool IsCollapsed, PaneCollapse Collapse);

/// <summary>
/// Position of one splitter. Moving it changes the size of the frame of <see cref="FrameId"/> (currently <see cref="Size"/> px).
/// <see cref="Direction"/> is whether the size increases (+1) or decreases (-1) when it is moved right or down.
/// </summary>
internal sealed record PlacedSplitter(string FrameId, SplitAxis Axis, string Style, double Size, int Direction, double? MinSize = null, double? MaxSize = null);

/// <summary>
/// Pure function that builds the positions of panes and splitters from the arrangement declaration and the current state (changed sizes, collapsing, maximizing).
/// It does not know the window size, so positions are stated as CSS expressions (`calc`) relative to the area. Panes are laid out flat under one parent, so
/// panes present in both arrangements are not recreated when the arrangement is switched.
/// </summary>
internal static class PaneArrangementLayout
{
    private const string SplitterSize = "var(--splitter-size)";

    // Height of a collapsed frame = the pane header + the top and bottom borders.
    private const string CollapsedSize = "var(--pane-header-height) + 2px";

    public static ArrangementLayout Compute(
        PaneArrangement arrangement,
        IReadOnlyDictionary<string, double> sizes,
        IReadOnlySet<PaneSlot> collapsed,
        PaneSlot? maximized)
    {
        var panes = new List<PlacedPane>();
        var splitters = new List<PlacedSplitter>();
        var whole = new Extent("0px", "100%");
        Place(arrangement.Root, "0", whole, whole, sizes, collapsed, panes, splitters);
        for (var i = 0; i < panes.Count; i++)
        {
            panes[i] = panes[i] with
            {
                Collapse = CollapseGroup(arrangement, panes[i].Slot).Count switch { 0 => PaneCollapse.None, 1 => PaneCollapse.Alone, _ => PaneCollapse.Row },
            };
        }

        if (maximized is { } slot)
        {
            // Show the one maximized pane over the whole area and hide the others (do not remove them; removing makes the panes be recreated).
            for (var i = 0; i < panes.Count; i++)
            {
                panes[i] = panes[i].Slot == slot
                    ? panes[i] with { Style = "inset:0", IsCollapsed = false, Collapse = PaneCollapse.None }
                    : panes[i] with { Style = "display:none" };
            }
        }

        return new ArrangementLayout(panes, splitters);
    }

    /// <summary>
    /// Panes collapsed together. If the pane is inside a fixed child of a frame split into rows, all panes in that child (of panes side by side, the height of only one cannot be collapsed).
    /// Empty if it is in none of them (collapsing a pane on the rest side frees no space, so it cannot be collapsed).
    /// </summary>
    public static IReadOnlyList<PaneSlot> CollapseGroup(PaneArrangement arrangement, PaneSlot slot) =>
        FindCollapseGroup(arrangement.Root, slot, rowFrame: null) ?? [];

    public static IReadOnlyList<PaneSlot> InitiallyCollapsed(PaneArrangement arrangement)
    {
        var slots = new List<PaneSlot>();
        Collect(arrangement.Root, slots);
        return slots;

        static void Collect(ArrangementFrame frame, List<PaneSlot> slots)
        {
            if (frame is PaneCell cell)
            {
                if (cell.IsInitiallyCollapsed)
                {
                    slots.Add(cell.Slot);
                }

                return;
            }

            foreach (var child in ((SplitFrame)frame).Children)
            {
                Collect(child, slots);
            }
        }
    }

    private static IReadOnlyList<PaneSlot>? FindCollapseGroup(ArrangementFrame frame, PaneSlot slot, ArrangementFrame? rowFrame)
    {
        if (frame is PaneCell cell)
        {
            return cell.Slot != slot || rowFrame is null ? null : PanesUnder(rowFrame);
        }

        var split = (SplitFrame)frame;
        foreach (var child in split.Children)
        {
            var found = FindCollapseGroup(child, slot, split.Axis == SplitAxis.Rows && child.Size is not null ? child : rowFrame);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static List<PaneSlot> PanesUnder(ArrangementFrame frame)
    {
        var slots = new List<PaneSlot>();
        Collect(frame, slots);
        return slots;

        static void Collect(ArrangementFrame frame, List<PaneSlot> slots)
        {
            if (frame is PaneCell cell)
            {
                slots.Add(cell.Slot);
                return;
            }

            foreach (var child in ((SplitFrame)frame).Children)
            {
                Collect(child, slots);
            }
        }
    }

    private static void Place(
        ArrangementFrame frame,
        string id,
        Extent x,
        Extent y,
        IReadOnlyDictionary<string, double> sizes,
        IReadOnlySet<PaneSlot> collapsed,
        List<PlacedPane> panes,
        List<PlacedSplitter> splitters)
    {
        if (frame is PaneCell cell)
        {
            panes.Add(new PlacedPane(cell.Slot, Style(x, y), collapsed.Contains(cell.Slot), PaneCollapse.None));
            return;
        }

        var split = (SplitFrame)frame;
        var isRows = split.Axis == SplitAxis.Rows;
        var along = isRows ? y : x;
        var children = split.Children;
        var restIndex = IndexOfRest(children);

        // A splitter changes the size of the fixed child on the side near the rest. If the size of that child cannot be changed, no splitter is shown.
        var hasSplitter = new bool[children.Count - 1];
        var splitterCount = 0;
        for (var i = 0; i < hasSplitter.Length; i++)
        {
            hasSplitter[i] = children[i < restIndex ? i : i + 1].IsResizable;
            splitterCount += hasSplitter[i] ? 1 : 0;
        }

        var current = new double[children.Count];
        var fixedTotal = 0.0;
        for (var i = 0; i < children.Count; i++)
        {
            if (i != restIndex)
            {
                current[i] = sizes.GetValueOrDefault(ChildId(id, i), children[i].Size!.Value);
                fixedTotal += current[i];
            }
        }

        var size = new string[children.Count];
        var taken = new List<string>();
        for (var i = 0; i < children.Count; i++)
        {
            if (i == restIndex)
            {
                continue;
            }

            size[i] = isRows && PanesUnder(children[i]).TrueForAll(collapsed.Contains)
                ? CollapsedSize
                : FixedSize(current[i], fixedTotal, along.Size, split.RestMinSize, splitterCount);
            taken.Add(size[i]);
        }

        for (var i = 0; i < splitterCount; i++)
        {
            taken.Add(SplitterSize);
        }

        // The rest never goes below 0 (if the area is too small, the later children overflow the area; they do not overlap the earlier ones).
        size[restIndex] = taken.Count == 0 ? along.Size : $"max(0px, {along.Size} - ({string.Join(" + ", taken)}))";

        // Stack in order from the start. A splitter is placed between the child it changes and the rest.
        var cursor = along.Start;
        for (var i = 0; i < children.Count; i++)
        {
            var extent = new Extent(cursor, size[i]);
            Place(children[i], ChildId(id, i), isRows ? x : extent, isRows ? extent : y, sizes, collapsed, panes, splitters);
            cursor = $"{cursor} + {size[i]}";

            if (i < hasSplitter.Length && hasSplitter[i])
            {
                var target = i < restIndex ? i : i + 1;
                splitters.Add(Splitter(split.Axis, x, y, cursor, ChildId(id, target), current[target], i < restIndex ? 1 : -1, children[target] as PaneCell));
                cursor = $"{cursor} + {SplitterSize}";
            }
        }
    }

    private static int IndexOfRest(IReadOnlyList<ArrangementFrame> children)
    {
        for (var i = 0; i < children.Count; i++)
        {
            if (children[i].Size is null)
            {
                return i;
            }
        }

        throw new InvalidOperationException("A split frame needs a child that takes the rest.");
    }

    // If the rest has a lower limit, the fixed children absorb the shortage of area by the same ratio (the rest does not fall below its lower limit).
    private static string FixedSize(double current, double fixedTotal, string available, double restMinSize, int splitterCount)
    {
        if (restMinSize <= 0)
        {
            return Px(current);
        }

        var reserved = splitterCount == 0 ? Px(restMinSize) : $"{Px(restMinSize)} - {SplitterSize} * {splitterCount}";
        var ratio = (current / fixedTotal).ToString("0.######", CultureInfo.InvariantCulture);
        return $"max(0px, min({Px(current)}, ({available} - {reserved}) * {ratio}))";
    }

    private static PlacedSplitter Splitter(SplitAxis axis, Extent x, Extent y, string start, string frameId, double size, int direction, PaneCell? cell)
    {
        var bar = new Extent(start, SplitterSize);
        var style = axis == SplitAxis.Rows ? Style(x, bar) : Style(bar, y);
        return new PlacedSplitter(frameId, axis, style, size, direction, cell?.MinSize, cell?.MaxSize);
    }

    private static string ChildId(string id, int index) => $"{id}/{index.ToString(CultureInfo.InvariantCulture)}";

    private static string Style(Extent x, Extent y) =>
        $"left:calc({x.Start});top:calc({y.Start});width:calc({x.Size});height:calc({y.Size})";

    private static string Px(double value) => $"{value.ToString("0.##", CultureInfo.InvariantCulture)}px";

    /// <summary>Extent in one direction (a CSS sum expression, placed inside `calc`).</summary>
    private readonly record struct Extent(string Start, string Size);
}
