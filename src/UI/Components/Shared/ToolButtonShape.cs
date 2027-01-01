namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>Shape of ToolButton.</summary>
public enum ToolButtonShape
{
    /// <summary>Rectangle with small corners. The content is one label (the verb of the operation).</summary>
    Square,

    /// <summary>Pill. Represents a current value (filter), with a label and small marks lined up inside.</summary>
    Pill,

    /// <summary>Borderless button. Shows the current state in text, and a click lets it be chosen again (where to read, in the toolbar). Distinguished from operation buttons.</summary>
    Bare,

    /// <summary>One segment of a joined switch. Lined up, they look like one part, and the shape tells that one of them is to be chosen.</summary>
    Segment,
}
