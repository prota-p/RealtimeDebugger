namespace RealtimeDebugger.UI.State.Focus;

/// <summary>Rules that move the Focus (invisible panes). While one is failing, a lamp in the status bar shows its name.</summary>
internal enum FocusPolicyKind
{
    /// <summary>Following the run (in LIVE, when the focused run ends, switches to its successor).</summary>
    RunFollow,

    /// <summary>Seek (in a Recording, places the snapshot of the focused tick).</summary>
    Seek,

    /// <summary>Focus and URL (copies the Focus to the URL).</summary>
    FocusUrl,

    /// <summary>Focused node and focused hit (released when what they point to is gone from where the Focus reads).</summary>
    FocusNode,

    /// <summary>Focused place (resolves the place in the focused run and sets its identity and name).</summary>
    FocusPlace,
}
