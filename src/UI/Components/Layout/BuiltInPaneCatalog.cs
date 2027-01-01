using RealtimeDebugger.UI.Arrangement;
using RealtimeDebugger.UI.Components.Code;
using RealtimeDebugger.UI.Components.ObservationConfiguration;
using RealtimeDebugger.UI.Components.Methods;
using RealtimeDebugger.UI.Components.Scope;
using RealtimeDebugger.UI.Components.Screenshots;
using RealtimeDebugger.UI.Components.StatusBar;
using RealtimeDebugger.UI.Components.Timeline;
using RealtimeDebugger.UI.Components.Toolbar;
using RealtimeDebugger.UI.Components.TraceLog;
using RealtimeDebugger.UI.Components.Values;

namespace RealtimeDebugger.UI.Components.Layout;

/// <summary>The built-in panes (one per slot). The list of Recordings is not a pane; the toolbar opens it in a dialog.</summary>
internal static class BuiltInPaneCatalog
{
    private static readonly IReadOnlyDictionary<PaneSlot, Type> ImplementedPanes = new Dictionary<PaneSlot, Type>
    {
        [PaneSlot.Toolbar] = typeof(ToolbarPane),
        [PaneSlot.Timeline] = typeof(TimelinePane),
        [PaneSlot.Explorer] = typeof(ScopeTreePane),
        [PaneSlot.Methods] = typeof(MethodListPane),
        [PaneSlot.Code] = typeof(CodeViewPane),
        [PaneSlot.Values] = typeof(ValuesPane),
        [PaneSlot.Screen] = typeof(ScreenshotPane),
        [PaneSlot.ObservationSets] = typeof(ObservationSetsPane),
        [PaneSlot.TraceLog] = typeof(TraceLogPane),
        [PaneSlot.StatusBar] = typeof(StatusBarPane),
    };

    public static PaneCatalog Create() => new(
        [.. Enum.GetValues<PaneSlot>().Select(CreatePlacement)]);

    private static PanePlacement CreatePlacement(PaneSlot slot) =>
        ImplementedPanes.TryGetValue(slot, out var paneType)
            ? new PanePlacement(slot, paneType)
            : throw new ArgumentOutOfRangeException(nameof(slot), slot, "No pane is defined for the slot.");
}
