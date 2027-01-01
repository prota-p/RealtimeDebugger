using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Binds the rows of the current set to the statements of a connected project (one build), and builds the payload to send and the binding result of each row.</summary>
/// <remarks>
/// Looks only at the current set (configuration-persistence.md「観測設定の適用モデル」). Things that cannot coexist (two rows that point to the same statement) are all made Invalid, without silently choosing one.
/// A row names one statement, and in the form to send it is expanded to all statements of the statement start of the named statement (<see cref="StatementStarts"/>). The binding result is per row (the named statement).
/// Bound means only that the row could be materialized into the payload; it does not guarantee delivery or acceptance.
/// </remarks>
internal static class ObservationConfigurationBindingJudge
{
    public static ProjectBinding Judge(ObservedProject project, AcceptedObservationConfiguration configuration)
    {
        var statementCount = project.InstrumentationMap.StatementMappings.Count;
        var statementStarts = project.StatementStarts;
        var flags = new StatementFlagBuffer(statementCount);
        var localsNotRecorded = new StatementFlagBuffer(statementCount);
        var tracepointResults = new List<ObservationConfigurationEntryBindingResult>();
        var watchExpressionResults = new List<ObservationConfigurationEntryBindingResult>();
        var waitPointResults = new List<ObservationConfigurationEntryBindingResult>();
        var watchExpressions = new List<WatchExpressionBinding>();
        var waitPoints = new List<WaitPointBinding>();

        var set = configuration.CurrentSet;
        var rows = set.Rows.Where(row => row.ProjectStableKey == project.ProjectStableKey).ToList();
        // Two rows that point to the same statement start cannot coexist, just like two rows that point to the same statement
        var rowsByStart = rows.GroupBy(row => statementStarts.KeyOf(row.StatementId)).ToDictionary(group => group.Key, group => group.Select(row => row.StatementId).ToList());

        foreach (var row in rows)
        {
            if (!row.IsTracing && row.Wait == null)
            {
                continue;
            }

            var (status, reason) = JudgeRow(project, set, row, rowsByStart[statementStarts.KeyOf(row.StatementId)], statementCount);
            // Bound rows have different statement starts, so the expanded statements do not overlap (the same statement is never sent twice)
            var members = status == ObservationConfigurationEntryBindingStatus.Bound ? statementStarts.Of(row.StatementId).ToArray() : [];
            if (row.IsTracing)
            {
                tracepointResults.Add(new(row.StatementId, null, status, reason));
                foreach (var member in members)
                {
                    flags.Set(member);
                    if (!row.Trace!.RecordLocals)
                    {
                        localsNotRecorded.Set(member);
                    }
                }

                foreach (var watchExpression in row.Trace!.WatchExpressions)
                {
                    watchExpressionResults.Add(new(row.StatementId, watchExpression.Expression, status, reason));
                    foreach (var member in members)
                    {
                        watchExpressions.Add(new WatchExpressionBinding(member, watchExpression));
                    }
                }
            }

            if (row.Wait is { } wait)
            {
                waitPointResults.Add(new(row.StatementId, null, status, reason));
                foreach (var member in members)
                {
                    waitPoints.Add(new WaitPointBinding(member, wait));
                }
            }
        }

        return new ProjectBinding(flags.ToArray(), localsNotRecorded.ToArray(), watchExpressions, waitPoints, tracepointResults, watchExpressionResults, waitPointResults);
    }

    private static (ObservationConfigurationEntryBindingStatus Status, string? Reason) JudgeRow(
        ObservedProject project,
        ObservationSet set,
        ObservationSetRow row,
        List<int> rowsOfStart,
        int statementCount)
    {
        if (rowsOfStart.Count(statementId => statementId == row.StatementId) > 1)
        {
            return (ObservationConfigurationEntryBindingStatus.Invalid, $"duplicate row for StatementId {row.StatementId} in set '{set.Id}'");
        }

        if (rowsOfStart.Count > 1)
        {
            var others = string.Join(", ", rowsOfStart.Where(statementId => statementId != row.StatementId).Distinct());
            return (ObservationConfigurationEntryBindingStatus.Invalid, $"duplicate row for the statement start of StatementId {row.StatementId} in set '{set.Id}' (also StatementId {others})");
        }

        if (row.StatementId < 0 || row.StatementId >= statementCount)
        {
            return (ObservationConfigurationEntryBindingStatus.Unbound, $"StatementId {row.StatementId} is outside the instrumentation map (StatementCount={statementCount})");
        }

        // A row in the registry always has an anchor (input validation guarantees it).
        return project.StatementAnchors.MismatchOf(row.StatementId, row.Anchor!) is { } mismatch
            ? (ObservationConfigurationEntryBindingStatus.Unbound, $"the anchor does not match StatementId {row.StatementId} of this build: {mismatch}")
            : (ObservationConfigurationEntryBindingStatus.Bound, null);
    }
}

/// <summary>Result of fitting to one build: the form sent to the debuggee, and the binding results per kind.</summary>
/// <param name="LocalsNotRecordedBits">Tracepoints that do not capture Locals (a subset of <paramref name="TracepointBits"/>).</param>
internal sealed record ProjectBinding(
    int[] TracepointBits,
    int[] LocalsNotRecordedBits,
    IReadOnlyList<WatchExpressionBinding> WatchExpressions,
    IReadOnlyList<WaitPointBinding> WaitPoints,
    IReadOnlyList<ObservationConfigurationEntryBindingResult> TracepointResults,
    IReadOnlyList<ObservationConfigurationEntryBindingResult> WatchExpressionResults,
    IReadOnlyList<ObservationConfigurationEntryBindingResult> WaitPointResults);

/// <summary>One Watch Expression whose binding succeeded (the form sent to the debuggee).</summary>
internal readonly record struct WatchExpressionBinding(int StatementId, WatchExpression WatchExpression);

/// <summary>One wait whose binding succeeded (the form sent to the debuggee). Wait is finite or <see cref="System.Threading.Timeout.InfiniteTimeSpan"/>.</summary>
internal readonly record struct WaitPointBinding(int StatementId, TimeSpan Wait);
