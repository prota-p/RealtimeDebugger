namespace RealtimeDebugger.UI.Components.Layout;

/// <summary>Labels for the controls of the pane frame. The layout assembles and passes them, so that the part does not inject <see cref="Text.IUiText"/>.</summary>
/// <param name="CollapseRow">The collapse button when the panes beside it collapse together.</param>
/// <param name="ViewOptions">`⋯` in the heading (view options).</param>
public sealed record PaneChromeLabels(string Collapse, string Expand, string CollapseRow, string ExpandRow, string Maximize, string Restore, string ViewOptions);
