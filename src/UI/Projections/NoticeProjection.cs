using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The summary of Notices shown in a notice bar: the latest one, all that are effective for the same destination (for hover), and the number of old Notices dropped by the retention limit.</summary>
/// <param name="Dropped">The number of old Notices dropped by the retention limit (regardless of destination. Whether any of the dropped ones had the same destination is unknown).</param>
public sealed record NoticeDigest(Notice Latest, IReadOnlyList<Notice> All, long Dropped = 0)
{
    /// <summary>How many there are besides the latest one (`+N`).</summary>
    public int Others => All.Count - 1;

    public bool Equals(NoticeDigest? other) =>
        other is not null && Latest.Sequence == other.Latest.Sequence && All.Count == other.All.Count && Dropped == other.Dropped;

    public override int GetHashCode() => HashCode.Combine(Latest.Sequence, All.Count, Dropped);
}

/// <summary>Where a click on a Notice jumps to (the destination resolved to the coordinates of the Focus). Only run / project if it is not determined down to the statement.</summary>
public sealed record NoticeTarget(Guid RunId, Guid? BuildId, int? FileIndex, int? StatementId);

/// <summary>The copy of the Notices + the current state → "which Notices are still effective, and where to show them" (ui/problems.md「問題の表示」 rule 2). Pure functions.</summary>
/// <remarks>
/// The lifetime of a Notice follows what it points to, and it never expires by time: the rejection of a configuration operation lasts until the Revision advances; the others (registration rejection, internal inconsistency, etc.) last while the run is alive
/// (those not addressed to a run = the rejection of a process, and not having recorded the observations of a connection whose run is unknown, are addressed to the debugger, so they do not disappear).
/// </remarks>
internal static class NoticeProjection
{
    public static bool IsEffective(Notice notice, long currentRevision, IReadOnlyList<RunState> runs) => notice.Kind switch
    {
        NoticeKind.ObservationConfigurationRejected => notice.Revision == currentRevision,
        // Unknown kinds are also shown rather than hidden with their lifetime unknown (while the run is alive, if addressed to a run).
        _ => notice.RunId is not { } runId || FindRun(runs, runId) is { IsRunning: true },
    };

    /// <summary>
    /// The number of old Notices dropped by the retention limit. Sequence numbers are assigned from 1 without gaps and the oldest are dropped first, so it is the count before the oldest remaining sequence number.
    /// </summary>
    public static long Dropped(IReadOnlyList<Notice> notices) => notices.Count == 0 ? 0 : notices[0].Sequence - 1;

    /// <summary>The effective Notices in Sequence order (old → new).</summary>
    public static IReadOnlyList<Notice> Effective(IReadOnlyList<Notice> notices, long currentRevision, IReadOnlyList<RunState> runs)
    {
        List<Notice>? effective = null;
        foreach (var notice in notices)
        {
            if (IsEffective(notice, currentRevision, runs))
            {
                (effective ??= []).Add(notice);
            }
        }

        return effective ?? [];
    }

    /// <summary>The notice bar for rejections of configuration operations. If <paramref name="projectStableKey"/> is given, only those addressed to the project (Code); if null, regardless of destination (the Observation Sets list = debugger scope).</summary>
    public static NoticeDigest? ObservationConfigurationRejections(IReadOnlyList<Notice> notices, long currentRevision, string? projectStableKey = null)
    {
        List<Notice>? matched = null;
        foreach (var notice in notices)
        {
            if (notice.Kind == NoticeKind.ObservationConfigurationRejected
                && notice.Revision == currentRevision
                && (projectStableKey is null || string.Equals(notice.ProjectStableKey, projectStableKey, StringComparison.Ordinal)))
            {
                (matched ??= []).Add(notice);
            }
        }

        return matched is null ? null : new NoticeDigest(matched[^1], matched, Dropped(notices));
    }

    /// <summary>Resolves the destination to the coordinates of the Focus. A destination without a run is searched for among the connected runs by project key (live runs and newer runs take priority), down to the statement if it is in the Map. Null if it cannot be resolved.</summary>
    public static NoticeTarget? Destination(Notice notice, IReadOnlyList<RunState> runs)
    {
        if (notice.RunId is { } runId)
        {
            var run = FindRun(runs, runId);
            if (run is null)
            {
                return null;
            }

            var project = notice.BuildId is { } buildId ? run.FindProject(buildId) : FindProjectByKey(run, notice.ProjectStableKey);
            return Resolve(run, project, notice.StatementId);
        }

        if (notice.ProjectStableKey is not { } key)
        {
            return null;
        }

        RunState? best = null;
        RunProjectState? bestProject = null;
        for (var i = runs.Count - 1; i >= 0; i--)
        {
            var run = runs[i];
            if (FindProjectByKey(run, key) is not { } project)
            {
                continue;
            }

            if (best is null || (!best.IsRunning && run.IsRunning))
            {
                best = run;
                bestProject = project;
            }

            if (best.IsRunning)
            {
                break;
            }
        }

        return best is null ? null : Resolve(best, bestProject, notice.StatementId);
    }

    private static NoticeTarget Resolve(RunState run, RunProjectState? project, int? statementId)
    {
        if (project is null)
        {
            return new NoticeTarget(run.RunId, null, null, null);
        }

        var statements = project.InstrumentationMap.StatementMappings;
        return statementId is { } id && (uint)id < (uint)statements.Count
            ? new NoticeTarget(run.RunId, project.BuildId, statements[id].FileId, id)
            : new NoticeTarget(run.RunId, project.BuildId, null, null);
    }

    private static RunState? FindRun(IReadOnlyList<RunState> runs, Guid runId)
    {
        foreach (var run in runs)
        {
            if (run.RunId == runId)
            {
                return run;
            }
        }

        return null;
    }

    private static RunProjectState? FindProjectByKey(RunState run, string? projectStableKey)
    {
        if (string.IsNullOrEmpty(projectStableKey))
        {
            return null;
        }

        foreach (var project in run.Projects)
        {
            if (string.Equals(project.InstrumentationMap.ProjectStableKey, projectStableKey, StringComparison.Ordinal))
            {
                return project;
            }
        }

        return null;
    }
}
