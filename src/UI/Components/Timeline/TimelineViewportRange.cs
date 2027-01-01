namespace RealtimeDebugger.UI.Components.Timeline;

/// <summary>The range by which the timeline container tells the parent "what to draw now". Column numbers are serial from the start of the total columns.</summary>
/// <param name="FirstColumn">The column to start drawing at (before the start of the visible range by the overscan).</param>
/// <param name="ColumnCount">Number of columns to draw (visible range + overscan before and after. Never exceeds the total columns).</param>
public readonly record struct TimelineViewportRange(int FirstColumn, int ColumnCount);
