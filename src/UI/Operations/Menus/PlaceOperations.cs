using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;

namespace RealtimeDebugger.UI.Operations.Menus;

/// <summary>
/// Menus of operations on places (project, file, method). Go (`Filter Trace Log here`) and copy are always shown; items that request intent are shown only when it can be requested.
/// If a `Screenshot` is placed on the project, its section follows the project section (the contents are the same as the `Screenshot`'s own menu).
/// </summary>
internal static class PlaceOperations
{
    /// <param name="canRequestIntent">Whether intent can be requested (viewing live; it cannot be requested during a Recording). For a project without a key it cannot be requested regardless of this.</param>
    public static IReadOnlyList<OperationSection> Menu(PlaceOperationTarget target, AcceptedObservationConfiguration accepted, bool canRequestIntent) => target switch
    {
        ProjectPlaceOperationTarget project => Project(project, accepted, canRequestIntent),
        FilePlaceOperationTarget file => [new(file, [new(OperationKind.FilterTraceLogHere, OperationGroup.Go), new(OperationKind.CopyPath, OperationGroup.Copy)])],
        MethodPlaceOperationTarget method => [new(method, [new(OperationKind.FilterTraceLogHere, OperationGroup.Go), new(OperationKind.CopyName, OperationGroup.Copy)])],
        _ => [],
    };

    private static IReadOnlyList<OperationSection> Project(ProjectPlaceOperationTarget project, AcceptedObservationConfiguration accepted, bool canRequestIntent)
    {
        var screenshot = canRequestIntent && project.ProjectStableKey is { Length: > 0 } key ? new ScreenshotOperationTarget(key) : null;
        var screenshotItems = screenshot is null ? [] : ObservationSetOperations.ScreenshotItems(screenshot, accepted);

        var items = new List<OperationItem>(3) { new(OperationKind.FilterTraceLogHere, OperationGroup.Go) };
        if (screenshot is not null && screenshotItems.Count == 0)
        {
            items.Add(new(OperationKind.AddScreenshot, OperationGroup.Add));
        }

        items.Add(new(OperationKind.CopyPath, OperationGroup.Copy));

        return screenshotItems.Count == 0
            ? [new(project, items)]
            : [new(project, items), new(screenshot!, screenshotItems)];
    }
}
