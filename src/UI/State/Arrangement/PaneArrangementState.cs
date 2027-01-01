using RealtimeDebugger.UI.Arrangement;

namespace RealtimeDebugger.UI.State.Arrangement;

/// <summary>
/// The Pane Arrangement the Viewpoint has selected. One per Viewpoint (circuit) like the Focus (FocusState), and orthogonal to the Focus (switching it does not change the Focus).
/// The toolbar switches it, the Layout reads and draws it, and the invisible pane for the URL copies it.
/// </summary>
internal sealed class PaneArrangementState
{
    public PaneArrangement Selected { get; private set; } = PaneArrangements.Code;

    /// <summary>The arrangement was switched. Called on the renderer (only screen operations and restoration from the URL switch it).</summary>
    public event Action? Changed;

    public void Select(PaneArrangement arrangement)
    {
        if (ReferenceEquals(Selected, arrangement))
        {
            return;
        }

        Selected = arrangement;
        Changed?.Invoke();
    }
}
