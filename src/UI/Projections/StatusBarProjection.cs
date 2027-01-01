using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The Focus always shown in the status bar (run · file · method · statement · tick).</summary>
public sealed record FocusSummary(
    Guid RunId,
    string RunLabel,
    string? FileName,
    string? MethodName,
    int? StatementId,
    ulong TickSeq,
    DateTimeOffset TickAt)
{
    /// <summary>The line number of the statement of the Focus (when the Map has the statement). The screen refers to a statement by its line number.</summary>
    public int? StatementLine { get; init; }

    /// <summary>The place the Focus is waiting for (the run does not have the project). Null if not waiting.</summary>
    public FocusPlaceWait? Waiting { get; init; }
}

/// <summary>Where a click on the held mark jumps to (a statement held infinitely).</summary>
/// <param name="Threads">The number of threads held infinitely at the statement.</param>
public sealed record HeldTarget(Guid RunId, Guid BuildId, int FileIndex, int StatementId, int Threads, DateTimeOffset Since);

/// <summary>Where a click on a configuration problem (one that points to a statement in the Map) jumps to.</summary>
public sealed record StatementTarget(Guid RunId, Guid BuildId, int FileIndex, int StatementId);

/// <summary>The display content of the status bar.</summary>
/// <param name="ObservationConfigurationProblems">The number of state-type problems of the configuration (Unbound + Invalid + compile rejection + persistence failure).</param>
/// <param name="ObservationConfigurationTargets">Those among them that can jump to a statement (Unbound and persistence failure cannot).</param>
/// <param name="Loss">The cumulative count of the Observation Loss carried on ticks (since the start of the run).</param>
/// <param name="IncompleteRuns">The number of runs whose record is not complete (has a mark of observations that could not be put on the record, or was disconnected without an end signal). It has no count, so it is not added to <paramref name="Loss"/>.</param>
/// <param name="Notices">The number of effective Notices.</param>
/// <param name="LatestNotice">The destination of the latest effective Notice (null if it cannot be resolved).</param>
/// <param name="DroppedNotices">The number of old Notices dropped by the retention limit (whether they are effective is unknown, so they are not added to <paramref name="Notices"/> and are told on hover).</param>
public sealed record StatusBarView(
    FocusSummary? Focus,
    int RunningRuns,
    int TotalRuns,
    IReadOnlyList<HeldTarget> Held,
    long Loss,
    int IncompleteRuns,
    int ObservationConfigurationProblems,
    IReadOnlyList<StatementTarget> ObservationConfigurationTargets,
    int Notices,
    NoticeTarget? LatestNotice,
    long DroppedNotices = 0)
{
    /// <summary>The id and name of the current set (the set in operation. Shown even when the Focus has no run).</summary>
    public string CurrentSetId { get; init; } = ObservationSet.DefaultId;

    public string CurrentSetName { get; init; } = ObservationSet.DefaultId;

    /// <summary>The total, over all runs, of threads held infinitely.</summary>
    public int HeldThreads => Held.Sum(target => target.Threads);

    /// <summary>The total, over all runs, of threads in a finite wait (only the number is shown; they are not among the targets that clicks cycle through).</summary>
    public int HeldFiniteThreads { get; init; }

    public static readonly StatusBarView Empty = new(null, 0, 0, [], 0, 0, 0, [], 0, null);
}

/// <summary>The mapping from the Observation State Store + Focus → the status bar. held, loss, and configuration problems are totals over all runs (whether or not a run is alive). The numbers are the exact current numbers (ui/problems.md「問題の表示」 rule 4).</summary>
/// <remarks>The numbers (runs / held / loss / config / notices) are in the debugger scope, so they come from the live runs. Only the summary of the Focus comes from the run family read by the mode of the Focus (<paramref name="focusedRuns"/>).</remarks>
internal static class StatusBarProjection
{
    public static StatusBarView Build(
        IReadOnlyList<RunState> runs,
        ObservationConfigurationState configuration,
        IReadOnlyList<Notice> notices,
        FocusState focus,
        IObservationRuns? focusedRuns = null)
    {
        var held = new List<HeldTarget>();
        var heldFinite = 0;
        var configurationTargets = new List<StatementTarget>();
        var configurationProblems = 0;
        long loss = 0;
        foreach (var run in runs)
        {
            foreach (var project in run.Projects)
            {
                loss += project.LossCount;
                var statements = project.InstrumentationMap.StatementMappings;
                // Clicks cycle only through the statements held infinitely (a finite wait ends by itself if left alone). For finite, only add the number.
                foreach (var entry in project.Held.Values.OrderBy(entry => entry.StatementId))
                {
                    if ((uint)entry.StatementId >= (uint)statements.Count)
                    {
                        continue;
                    }

                    var threads = HeldCount.Of(entry);
                    heldFinite += threads.Finite;
                    if (threads.Infinite > 0)
                    {
                        held.Add(new HeldTarget(run.RunId, project.BuildId, statements[entry.StatementId].FileId, entry.StatementId, threads.Infinite, entry.Since));
                    }
                }

                var status = project.ObservationConfigurationStatus;
                configurationProblems += status.Bindings.UnboundCount;
                foreach (var report in status.Bindings.ByKind.Values)
                {
                    foreach (var entry in report.Entries)
                    {
                        if (entry.Status != ObservationConfigurationEntryBindingStatus.Bound && (uint)entry.StatementId < (uint)statements.Count)
                        {
                            configurationTargets.Add(new StatementTarget(run.RunId, project.BuildId, statements[entry.StatementId].FileId, entry.StatementId));
                        }
                    }
                }

                foreach (var result in status.CompilationFeedback.Results.Values)
                {
                    if (result.Status == TraceValueExpressionCompilationStatus.Accepted)
                    {
                        continue;
                    }

                    configurationProblems++;
                    if ((uint)result.StatementId < (uint)statements.Count)
                    {
                        configurationTargets.Add(new StatementTarget(run.RunId, project.BuildId, statements[result.StatementId].FileId, result.StatementId));
                    }
                }
            }
        }

        if (configuration.Persistence.LastFailure is not null)
        {
            configurationProblems++;
        }

        var effective = NoticeProjection.Effective(notices, configuration.Snapshot.Revision, runs);
        var latest = effective.Count > 0 ? NoticeProjection.Destination(effective[^1], runs) : null;

        return new StatusBarView(
            Summarize(focusedRuns?.Runs ?? runs, focus),
            runs.Count(run => run.IsRunning),
            runs.Count,
            held,
            loss,
            runs.Count(run => run.IsRecordIncomplete),
            configurationProblems,
            configurationTargets,
            effective.Count,
            latest,
            NoticeProjection.Dropped(notices))
        {
            CurrentSetId = configuration.Snapshot.Accepted.CurrentSetId,
            CurrentSetName = configuration.Snapshot.Accepted.CurrentSet.Name,
            HeldFiniteThreads = heldFinite,
        };
    }

    private static FocusSummary? Summarize(IReadOnlyList<RunState> runs, FocusState focus)
    {
        if (focus.RunId is not { } runId || runs.FirstOrDefault(run => run.RunId == runId) is not { } run)
        {
            return null;
        }

        var project = focus.BuildId is { } buildId ? run.FindProject(buildId) : null;
        var fileMappings = project?.InstrumentationMap.FileMappings;
        var file = project is not null && focus.FileIndex is { } fileIndex && (uint)fileIndex < (uint)fileMappings!.Count
            ? fileMappings[fileIndex]
            : null;
        var method = file is not null && focus.MethodIndex is { } methodIndex && (uint)methodIndex < (uint)file.MethodMappings.Count
            ? MethodDisplayName.Shorten(file.MethodMappings[methodIndex].MethodName, MethodDisplayName.SharedPrefixLength(file.MethodMappings))
            : null;

        return new FocusSummary(run.RunId, run.DisplayName, file?.FileRelativePath, method, focus.StatementId, run.TickSeq, run.LastTickAt)
        {
            StatementLine = project is not null && focus.StatementId is { } statementId && (uint)statementId < (uint)project.InstrumentationMap.StatementMappings.Count
                ? project.InstrumentationMap.StatementMappings[statementId].Span.StartLine
                : null,
            Waiting = FocusPlacePolicy.WaitingOf(run, focus.BuildId, focus.ProjectStableKey, focus.FileRelativePath),
        };
    }
}
