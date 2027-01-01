using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>One `Screenshot` that is capturing now: which run, by which project's `Screenshot`, and what it captures.</summary>
/// <param name="TargetText">The target in one line (the same text as the `Screenshot` row of the Observation Sets pane). Empty if the `Screenshot` was just removed and the capture has not stopped yet.</param>
/// <param name="WindowTitle">Title of the window being captured. null for the desktop.</param>
public sealed record CapturingRow(Guid RunId, string RunLabel, string ProjectStableKey, string TargetText, string? WindowTitle);

/// <summary>What the capture mark of the toolbar shows: the runs of the whole debugger whose screen is being captured now.</summary>
/// <param name="Runs">Number of runs being captured (capture is one per run, so this is the number of captures).</param>
public sealed record CapturingView(int Runs, IReadOnlyList<CapturingRow> Rows)
{
    public static readonly CapturingView None = new(0, []);
}

/// <summary>The mapping from the `Screenshot Coverage` of all live runs → the capture mark. It adds no state: it only shows the coverage in a place that is visible whichever pane is open.</summary>
/// <remarks>Not limited to the focused run: what must not be missed is the capture of a run that is not being looked at.</remarks>
internal static class CapturingProjection
{
    public static CapturingView Build(IReadOnlyList<RunState> runs, AcceptedObservationConfiguration accepted)
    {
        List<CapturingRow>? rows = null;
        var capturingRuns = 0;
        foreach (var run in runs)
        {
            var any = false;
            foreach (var (key, coverage) in run.ScreenshotCoverage.OrderBy(pair => pair.Key.ProjectStableKey, StringComparer.Ordinal))
            {
                if (coverage.State != ScreenshotCoverageState.Capturing)
                {
                    continue;
                }

                any = true;
                var target = accepted.Screenshots.GetValueOrDefault(key.ProjectStableKey) is { } entry
                    ? ObservationSetsProjection.TargetText(entry.Target, entry.Window)
                    : string.Empty;
                (rows ??= []).Add(new CapturingRow(run.RunId, run.DisplayName, key.ProjectStableKey, target, coverage.TargetTitle.Length == 0 ? null : coverage.TargetTitle));
            }

            if (any)
            {
                capturingRuns++;
            }
        }

        return rows is null ? CapturingView.None : new CapturingView(capturingRuns, rows);
    }
}
