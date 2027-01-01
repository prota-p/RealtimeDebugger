namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Maps an intensity (1 to 10) to the CSS variables that point to the theme tokens of that level.
/// </summary>
/// <remarks>
/// If a class per intensity (`heat-1` to `heat-10`) were written in the scoped CSS of each component,
/// the same 10-line mapping table would multiply by the number of components that show heat.
/// The mapping table is in this one place, and the CSS side only references `var(--heat)` once.
/// </remarks>
internal static class HeatStyle
{
    /// <summary>Returns null for intensity 0 (cold) = paints nothing.</summary>
    public static string? For(int intensity) =>
        intensity is <= 0 or > HeatIntensity.Levels
            ? null
            : $"--heat: var(--heat-{intensity}); --heat-edge: var(--heat-edge-{intensity});";

    /// <summary>Only the band at the left edge (the background is not painted). Used for elements whose inner segments have their own background, such as the container of a line.</summary>
    public static string? EdgeFor(int intensity) =>
        intensity is <= 0 or > HeatIntensity.Levels
            ? null
            : $"--heat-edge: var(--heat-edge-{intensity});";
}
