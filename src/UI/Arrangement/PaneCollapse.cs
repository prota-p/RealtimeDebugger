namespace RealtimeDebugger.UI.Arrangement;

/// <summary>What the collapse button of a pane does.</summary>
public enum PaneCollapse
{
    /// <summary>No button (collapsing would free no space).</summary>
    None,

    /// <summary>Collapses only this pane.</summary>
    Alone,

    /// <summary>Collapses the panes side by side with it too.</summary>
    Row,
}
