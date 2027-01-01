using System.Globalization;

namespace RealtimeDebugger.UI.State.View;

/// <summary>Order of Trace Log.</summary>
public enum TraceLogOrder
{
    /// <summary>Nesting of the Execution Tree (the basic one).</summary>
    Tree,

    /// <summary>Flat time order (one list of trace events).</summary>
    Time,
}

/// <summary>Columns of Trace Log. The order is fixed to the declaration order (no reordering). <see cref="Place"/> and <see cref="Values"/> cannot be removed.</summary>
public enum TraceLogColumn
{
    Time,
    Tick,
    Thread,
    Project,
    Place,
    Method,
    StatementId,
    Values,
}

/// <summary>
/// Width of the Place column. When automatic, it fits the contents (the indent of the deepest level and the longest text) on every operation by a person, up to 40% of the pane width.
/// When fixed by hand, it is the automatic width when the drag began plus the amount moved (kept as a CSS expression, without measuring the width).
/// </summary>
/// <param name="Chars">Width of the text (ch).</param>
/// <param name="IndentPx">Width of the indent (px).</param>
/// <param name="DraggedPx">Amount moved by hand. null = automatic.</param>
public sealed record TraceLogPlaceWidth(int Chars, int IndentPx, double? DraggedPx)
{
    /// <summary>Upper limit of the automatic width (ratio to the pane width).</summary>
    public const int AutoMaxPercent = 40;

    /// <summary>Lower and upper limits when fixed by hand.</summary>
    private const int MinChars = 4;
    private const int MaxPercent = 90;

    /// <summary>Width when there is nothing to show (roughly fits file name:line).</summary>
    public static TraceLogPlaceWidth Initial { get; } = new(24, 0, null);

    public bool IsFixed => DraggedPx is not null;

    /// <summary>CSS expression of the column width.</summary>
    public string Css
    {
        get
        {
            var auto = $"min(calc({Chars}ch + {IndentPx}px), {AutoMaxPercent}%)";
            return DraggedPx is { } dragged
                ? $"max({MinChars}ch, min(calc({auto} + {dragged.ToString("0.#", CultureInfo.InvariantCulture)}px), {MaxPercent}%))"
                : auto;
        }
    }

    /// <summary>The contents remeasured on an operation by a person. Not changed while fixed.</summary>
    public TraceLogPlaceWidth Fit(int chars, int indentPx) => IsFixed ? this : new(chars, indentPx, null);

    public TraceLogPlaceWidth Drag(double deltaPx) => this with { DraggedPx = (DraggedPx ?? 0) + deltaPx };

    public TraceLogPlaceWidth Auto() => this with { DraggedPx = null };
}

/// <summary>How one order (tree, time order) is presented: the columns shown and the width of Place.</summary>
public sealed record TraceLogOrderView(IReadOnlySet<TraceLogColumn> Columns, TraceLogPlaceWidth PlaceWidth)
{
    /// <summary>Default columns (Time, Place, Values).</summary>
    public static TraceLogOrderView Default { get; } = new(new HashSet<TraceLogColumn> { TraceLogColumn.Time, TraceLogColumn.Place, TraceLogColumn.Values }, TraceLogPlaceWidth.Initial);

    /// <summary>Columns that can be chosen (other than Place and Values). In column order.</summary>
    public static IReadOnlyList<TraceLogColumn> Optional { get; } =
        [TraceLogColumn.Time, TraceLogColumn.Tick, TraceLogColumn.Thread, TraceLogColumn.Project, TraceLogColumn.Method, TraceLogColumn.StatementId];

    public bool Shows(TraceLogColumn column) => Columns.Contains(column);

    /// <summary>Turns a column on or off. Place and Values cannot be removed.</summary>
    public TraceLogOrderView Toggle(TraceLogColumn column)
    {
        if (column is TraceLogColumn.Place or TraceLogColumn.Values)
        {
            return this;
        }

        var columns = new HashSet<TraceLogColumn>(Columns);
        if (!columns.Remove(column))
        {
            columns.Add(column);
        }

        return this with { Columns = columns };
    }
}

/// <summary>
/// View options of Trace Log (the order, and the columns and width per order). One value held by the view options of the Viewpoint (<c>ViewOptions</c>); volatile (returns to the initial state on reload).
/// Held only in named fields so that it can go in a future settings file for the whole debugger (there is no mechanism for saving).
/// </summary>
public sealed record TraceLogViewSettings(TraceLogOrder Order, TraceLogOrderView Tree, TraceLogOrderView Time)
{
    public static TraceLogViewSettings Default { get; } = new(TraceLogOrder.Tree, TraceLogOrderView.Default, TraceLogOrderView.Default);

    /// <summary>How the current order is presented.</summary>
    public TraceLogOrderView Current => Order == TraceLogOrder.Tree ? Tree : Time;

    public TraceLogViewSettings WithCurrent(TraceLogOrderView view) => Order == TraceLogOrder.Tree ? this with { Tree = view } : this with { Time = view };
}
