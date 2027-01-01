using RealtimeDebugger.Observation.Public.FocusLinks;

namespace RealtimeDebugger.UI.State.Focus;

/// <summary>The component of a Focus Link that could not be opened (the outermost one; the inner ones drop along with it).</summary>
internal enum FocusLinkPart
{
    /// <summary>The Recording does not exist or cannot be read.</summary>
    Recording,

    /// <summary>The number of Recordings that can be opened had reached its limit.</summary>
    RecordingLimitReached,

    Run,
    File,
    Method,
    Statement,

    /// <summary>The focused node is absent from where the Focus reads or does not match the place. Opened without selecting a node.</summary>
    Node,

    /// <summary>The snapshot of the tick to pin in LIVE cannot be built (outside the window, or the run has ended). Opened at Latest.</summary>
    Tick,

    /// <summary>The focused hit is not at that position of that tick. Opened without selecting a hit.</summary>
    Hit,

    /// <summary>Failed while opening (details are in the log).</summary>
    Failed,
}

/// <summary>
/// The part that could not be opened when a Focus Link was opened (a one-time announcement). <paramref name="OpenedAt"/> is the Focus that resulted from opening (excluding the tick);
/// once the Focus moves from there, the announcement has served its purpose (a pane compares it with the current Focus to decide whether to show it).
/// </summary>
internal sealed record FocusLinkMiss(FocusLinkPart Part, FocusSnapshot OpenedAt);
