namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>Whether a ToolButton is the way back from an unusual state (the operation that returns to the usual one, shown beside the state it leaves).</summary>
public enum ToolButtonWayBack
{
    /// <summary>An ordinary button.</summary>
    None,

    /// <summary>The way back from a state shown with the ordinary chosen fill (viewing a past position in time).</summary>
    Ordinary,

    /// <summary>The way back from a state shown with the emphasized fill (viewing a Recording).</summary>
    Emphasized,
}
