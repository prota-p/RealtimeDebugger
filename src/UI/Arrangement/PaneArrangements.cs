namespace RealtimeDebugger.UI.Arrangement;

/// <summary>The built-in Pane Arrangements.</summary>
internal static class PaneArrangements
{
    // The contents of the Timeline have a fixed height (scale + 3 tiers = 88 px, plus 36 px of the Plugin Track) and are not stretched.
    // The default and the upper limit are the height that shows everything (adding the frame header and the horizontal scroll bar); the lower limit is the height with the Plugin Track hidden.
    private const double TimelineHeight = 164;
    private const double TimelineMinHeight = TimelineHeight - 36;

    // Lower limit of the rest (Code, Trace Log) of a frame split into columns. Prevents it from being crushed to width 0 when the window is narrow.
    private const double RestMinWidth = 240;

    public static readonly PaneArrangement Code = new(
        "code",
        Rows(
            null,
            new PaneCell(PaneSlot.Timeline, TimelineHeight, MinSize: TimelineMinHeight, MaxSize: TimelineHeight),
            Columns(
                null,
                Rows(280, new PaneCell(PaneSlot.Explorer), new PaneCell(PaneSlot.Methods, 200)),
                new PaneCell(PaneSlot.Code),
                Rows(320, new PaneCell(PaneSlot.Values), new PaneCell(PaneSlot.Screen, 180))),
            Columns(200, new PaneCell(PaneSlot.ObservationSets, 480), new PaneCell(PaneSlot.TraceLog))));

    /// <summary>
    /// The trace-centered arrangement. Observation Sets on the left (with Explorer placed collapsed above), Trace Log in the center, and the app's screen, Code, and Values on the right.
    /// Methods is not placed.
    /// </summary>
    public static readonly PaneArrangement Trace = new(
        "trace",
        Rows(
            null,
            new PaneCell(PaneSlot.Timeline, TimelineHeight, MinSize: TimelineMinHeight, MaxSize: TimelineHeight),
            Columns(
                null,
                Rows(340, new PaneCell(PaneSlot.Explorer, 240, IsInitiallyCollapsed: true), new PaneCell(PaneSlot.ObservationSets)),
                new PaneCell(PaneSlot.TraceLog),
                Rows(460, new PaneCell(PaneSlot.Screen, 220), new PaneCell(PaneSlot.Code), new PaneCell(PaneSlot.Values, 220)))));

    /// <summary>The built-in arrangements (in the order shown in the switch operation).</summary>
    public static readonly IReadOnlyList<PaneArrangement> All = [Code, Trace];

    /// <summary>Looks up an arrangement by name. null for an unknown name.</summary>
    public static PaneArrangement? Find(string name) => All.FirstOrDefault(arrangement => arrangement.Name == name);

    private static SplitFrame Rows(double? size, params ArrangementFrame[] children) => new(SplitAxis.Rows, children, size);

    private static SplitFrame Columns(double? size, params ArrangementFrame[] children) =>
        new(SplitAxis.Columns, children, size, RestMinWidth);
}
