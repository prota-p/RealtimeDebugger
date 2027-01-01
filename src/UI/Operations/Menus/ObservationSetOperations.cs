using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.UI.Operations.Menus;

/// <summary>Menus of operations on groups (Observation Set, `Screenshot`). Lists only the items possible now, from the intent (configuration).</summary>
internal static class ObservationSetOperations
{
    /// <summary>
    /// The menu of an Observation Set: `Switch to this set` (when it is not the current set), `Rename…`, `Edit note…`, `Delete set` (not shown for `default`).
    /// Deleting a set that has rows happens only after confirmation (danger color). Empty if the set does not exist.
    /// </summary>
    public static IReadOnlyList<OperationSection> Menu(ObservationSetOperationTarget target, AcceptedObservationConfiguration accepted)
    {
        if (!accepted.Sets.TryGetValue(target.SetId, out var set))
        {
            return [];
        }

        var items = new List<OperationItem>(4);
        if (!string.Equals(accepted.CurrentSetId, set.Id, StringComparison.Ordinal))
        {
            items.Add(new(OperationKind.SwitchToSet, OperationGroup.Go));
        }

        items.Add(new(OperationKind.RenameSet, OperationGroup.Edit));
        items.Add(new(OperationKind.EditSetNote, OperationGroup.Edit));

        // `default` is a set that always exists (even if deleted, it continues to exist as an empty set), so the delete item is not shown.
        if (!string.Equals(set.Id, ObservationSet.DefaultId, StringComparison.Ordinal))
        {
            items.Add(new(OperationKind.DeleteSet, OperationGroup.Remove, IsDanger: set.Rows.Count > 0));
        }

        return [new(target, items)];
    }

    /// <summary>The menu of a `Screenshot` (`Target…`, `Remove`). Empty if the project has no `Screenshot`.</summary>
    public static IReadOnlyList<OperationSection> Screenshot(ScreenshotOperationTarget target, AcceptedObservationConfiguration accepted) =>
        ScreenshotItems(target, accepted) is { Count: > 0 } items ? [new(target, items)] : [];

    /// <summary>Items of a `Screenshot` (the menu of the `Screenshot`, and the `Screenshot` section of the project menu). Empty if there is none.</summary>
    public static IReadOnlyList<OperationItem> ScreenshotItems(ScreenshotOperationTarget target, AcceptedObservationConfiguration accepted) =>
        accepted.Screenshots.ContainsKey(target.ProjectStableKey)
            ? [new(OperationKind.ScreenshotTarget, OperationGroup.Edit), new(OperationKind.RemoveScreenshot, OperationGroup.Remove)]
            : [];
}
