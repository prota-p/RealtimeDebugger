using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The heat of the statements under a node, rolled up (the input of the heat bar). Strength = Age (the maximum intensity under it), length = the ratio of the statements under it that were hit within the fade window.
/// </summary>
public sealed record HeatSummary(int Intensity, int HotStatements, int TotalStatements)
{
    public static readonly HeatSummary Cold = new(0, 0, 0);

    /// <summary>The length of the heat bar (0 to 100). 0 if there are no statements.</summary>
    public int HitRatioPercent => TotalStatements == 0 ? 0 : (int)Math.Round(100.0 * HotStatements / TotalStatements);

    /// <summary>Folds several groups into one (run = the total of the projects under it, project = the total of the files under it).</summary>
    public HeatSummary Add(HeatSummary other) =>
        new(Math.Max(Intensity, other.Intensity), HotStatements + other.HotStatements, TotalStatements + other.TotalStatements);
}

/// <summary>Observation State Store (last hit ticks) → the heat rollup per node.</summary>
/// <remarks>
/// This is the only place that scans all statements (a tight loop for the visible nodes. Tens of µs for 50,000 statements).
/// The caller reads the current tick once beforehand and passes it (the reader's rule).
/// </remarks>
internal static class HeatRollup
{
    /// <summary>The rollup of a sequence of statementIds (per file / method).</summary>
    public static HeatSummary OfStatements(RunProjectState project, ulong currentTickSeq, ReadOnlySpan<int> statementIds)
    {
        var intensity = 0;
        var hot = 0;
        foreach (var statementId in statementIds)
        {
            var statementIntensity = HeatIntensity.FromLastHit(currentTickSeq, project.LastHitSeqOfStatement(statementId));
            if (statementIntensity > 0)
            {
                hot++;
                intensity = Math.Max(intensity, statementIntensity);
            }
        }

        return new HeatSummary(intensity, hot, statementIds.Length);
    }

    /// <summary>The rollup of a whole project (scans the array directly).</summary>
    public static HeatSummary OfProject(RunProjectState project, ulong currentTickSeq)
    {
        var intensity = 0;
        var hot = 0;
        var lastHits = project.LastHitByStatement;
        foreach (var lastHit in lastHits)
        {
            var statementIntensity = HeatIntensity.FromLastHit(currentTickSeq, lastHit);
            if (statementIntensity > 0)
            {
                hot++;
                intensity = Math.Max(intensity, statementIntensity);
            }
        }

        return new HeatSummary(intensity, hot, lastHits.Length);
    }
}
