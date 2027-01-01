using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>
/// The view interpretation of "the same logical process" (ui/overview.md「システム起因の関心遷移」). Follow key = the label, or if absent, the entry assembly + machine name.
/// A pure view interpretation that is not in the contract; both the mark on the run rows of the Explorer and run following refer to it (so the mark and the following never disagree).
/// The run chosen when the Focus has no run (<see cref="Default"/>) is also here.
/// </summary>
internal static class RunFollowPolicy
{
    /// <summary>
    /// The run chosen when the Focus has no run: the first in order among the runs whose same run id is running live. If none, the last in order. Null if empty.
    /// </summary>
    /// <param name="runs">The runs of the read source (the order of the Read Port = registration order).</param>
    /// <param name="liveRuns">The live runs (where to look up whether a run is alive. For a run of a Recording, only the record has ended).</param>
    public static RunState? Default(IReadOnlyList<RunState> runs, IReadOnlyList<RunState> liveRuns)
    {
        foreach (var run in runs)
        {
            if (IsRunningLive(liveRuns, run.RunId))
            {
                return run;
            }
        }

        return runs.Count > 0 ? runs[^1] : null;
    }

    /// <summary>Whether the live run with the same run id is running. If it is not in live, it has ended.</summary>
    public static bool IsRunningLive(IReadOnlyList<RunState> liveRuns, Guid runId)
    {
        foreach (var live in liveRuns)
        {
            if (live.RunId == runId)
            {
                return live.IsRunning;
            }
        }

        return false;
    }

    public static string KeyOf(RunState run) =>
        run.UserLabel.Length > 0 ? run.UserLabel : $"{run.EntryAssemblyName}@{run.MachineName}";

    /// <summary>The successor candidates of an ended run: runs whose follow key matches, that are alive, and that started at or after the ended run.</summary>
    public static IReadOnlyList<RunState> Successors(IReadOnlyList<RunState> runs, RunState terminated)
    {
        var key = KeyOf(terminated);

        return [.. runs.Where(run =>
            run.RunId != terminated.RunId
            && run.IsRunning
            && run.StartedAt >= terminated.StartedAt
            && KeyOf(run) == key)];
    }

    /// <summary>Switches only when there is exactly one candidate (never guesses when ambiguous).</summary>
    public static RunState? FindSuccessor(IReadOnlyList<RunState> runs, RunState terminated)
    {
        var successors = Successors(runs, terminated);
        return successors.Count == 1 ? successors[0] : null;
    }
}
