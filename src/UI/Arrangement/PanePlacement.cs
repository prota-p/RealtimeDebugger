using System.Collections.ObjectModel;

namespace RealtimeDebugger.UI.Arrangement;

/// <remarks>
/// The Pane Arrangement is read by every render, so the declaration itself must not be rewritten.
/// The type of <see cref="Parameters"/> is <c>IDictionary</c> because <c>DynamicComponent</c> requires it;
/// the actual object is a read-only view created only once at construction (repacking it on every render
/// would directly become allocation in high-frequency redraws such as dragging a splitter).
/// </remarks>
internal sealed class PanePlacement
{
    public PanePlacement(PaneSlot slot, Type componentType, IReadOnlyDictionary<string, object>? parameters = null)
    {
        Slot = slot;
        ComponentType = componentType;
        Parameters = parameters is null
            ? null
            : new ReadOnlyDictionary<string, object>(parameters.ToDictionary(entry => entry.Key, entry => entry.Value));
    }

    public PaneSlot Slot { get; }

    public Type ComponentType { get; }

    /// <summary>Parameters passed as is to `DynamicComponent`. Writing to it throws at run time.</summary>
    public IDictionary<string, object>? Parameters { get; }
}
