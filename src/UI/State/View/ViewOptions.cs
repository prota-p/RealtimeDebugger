using RealtimeDebugger.UI.Arrangement;

namespace RealtimeDebugger.UI.State.View;

/// <summary>
/// Values of the view options (choices only about presentation, neither Focus nor facts). Held only in named fields so that they can go in a future settings file for the whole debugger (B354).
/// </summary>
/// <param name="CodeInlineValues">Whether to show expression values to the right of the lines in Code (Inline values on or off).</param>
/// <param name="TraceLog">The order of Trace Log, and the columns and the width of Place per order.</param>
internal sealed record ViewOptionValues(bool CodeInlineValues, TraceLogViewSettings TraceLog)
{
    public static ViewOptionValues Default { get; } = new(true, TraceLogViewSettings.Default);
}

/// <summary>Where the view options popover is shown (the options of which pane, and where in the window).</summary>
internal sealed record ViewOptionsChooser(PaneSlot Pane, double X, double Y);

/// <summary>
/// View options (the `⋯` in the header, in coding-standards-ui.md「狭い画面の決まり」). One per Viewpoint (circuit); panes read from here and redraw when it changes. Not saved (volatile).
/// This also holds whether the options popover is open (the pane header and the column headers of Trace Log request the same popover). One host per window draws it.
/// </summary>
internal sealed class ViewOptions
{
    public ViewOptionValues Current { get; private set; } = ViewOptionValues.Default;

    /// <summary>The popover being shown. null if closed.</summary>
    public ViewOptionsChooser? Chooser { get; private set; }

    public event Action? Changed;

    public event Action? ChooserChanged;

    /// <summary>Whether the pane has view options (`⋯` is shown in its header).</summary>
    public static bool HasChoices(PaneSlot pane) => pane is PaneSlot.Code or PaneSlot.TraceLog;

    public void Update(Func<ViewOptionValues, ViewOptionValues> change)
    {
        var next = change(Current);
        if (next.Equals(Current))
        {
            return;
        }

        Current = next;
        Changed?.Invoke();
    }

    /// <summary>Shows the view options of this pane here (window coordinates). Does not open for a pane without options.</summary>
    public void OpenChooser(PaneSlot pane, double x, double y)
    {
        if (!HasChoices(pane))
        {
            return;
        }

        Chooser = new ViewOptionsChooser(pane, x, y);
        ChooserChanged?.Invoke();
    }

    public void CloseChooser()
    {
        if (Chooser is null)
        {
            return;
        }

        Chooser = null;
        ChooserChanged?.Invoke();
    }
}
