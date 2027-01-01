namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// Maps "how many ticks have passed since the last hit" to the display intensity (0 = not shown, 1 to 10 = strength).
/// The fact is the "last hit tick"; the decay is an interpretation for display, so it is on the Projection side.
/// </summary>
internal static class HeatIntensity
{
    /// <summary>The number of intensity levels. Pairs with the theme tokens `--heat-1..10`.</summary>
    public const int Levels = 10;

    public static int FromAge(ulong currentTickSeq, ulong lastHitSeq)
    {
        if (lastHitSeq > currentTickSeq)
        {
            return Levels;
        }

        var age = currentTickSeq - lastHitSeq;

        return age < (ulong)Levels ? Levels - (int)age : 0;
    }

    /// <summary>From the store's last hit value to the intensity. 0 is a sentinel (not executed), so it stays cold even when the tick is young.</summary>
    public static int FromLastHit(ulong currentTickSeq, ulong lastHitSeq) =>
        lastHitSeq == 0 ? 0 : FromAge(currentTickSeq, lastHitSeq);
}
