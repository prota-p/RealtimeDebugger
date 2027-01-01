namespace RealtimeDebugger.UI.Arrangement;

/// <summary>
/// Mapping between slots and the actual panes. The same in every arrangement (an arrangement decides only the positions of slots).
/// Also holds what the Layout places outside the arrangement (the toolbar and the status bar).
/// </summary>
internal sealed class PaneCatalog(IReadOnlyList<PanePlacement> placements)
{
    private readonly IReadOnlyList<PanePlacement> _placements = placements;

    public PanePlacement? Find(PaneSlot slot) => _placements.FirstOrDefault(p => p.Slot == slot);
}
