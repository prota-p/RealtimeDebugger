using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Chooses the run family to read by the Focus: the store's live runs for LIVE at the latest, the snapshot pinned by this Viewpoint for LIVE pinned, and the snapshot of the Recording for Recording.
/// A pane decides the read source with this one line, and the projections and parts after it do not know which they are drawing (item 3 of ui-internals.md「設計原則（骨格）」).
/// </summary>
/// <remarks>If the Recording the Focus points to is not open, returns a Read Port without runs (until the Seek Policy returns to LIVE). Keeps null branches out of the panes.</remarks>
internal static class FocusRuns
{
    public static IObservationRuns Of(IObservationState store, FocusState focus) => focus.Mode switch
    {
        FocusMode.Recording => store.OpenedRecording is { } opened && opened.RecordingId == focus.RecordingId
            ? opened
            : EmptyObservationRuns.Instance,
        // LIVE pinned: until the Seek Policy places the snapshot (or fails to place it and unpins), read the live latest.
        _ => focus.IsPinned && store.PinnedLive is { } pinned && pinned.RunId == focus.RunId ? pinned : store,
    };
}
