using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>How a Watch Expression differs between the shown hit (the record) and the current set (the intent).</summary>
public enum WatchGap
{
    /// <summary>In the current set, but the hit was recorded without it.</summary>
    NotRecorded,

    /// <summary>Recorded at the hit, but no longer in the current set.</summary>
    NotWatched,
}

/// <summary>One Watch Expression to show for a hit.</summary>
/// <param name="Gap">Null if the record and the intent agree, and for an expression rejected by compile.</param>
/// <param name="IsEditable">Whether the row of the current set that has the expression points to this very statement.</param>
internal readonly record struct ShownWatchExpression(
    string Expression, VariableNode? Recorded, WatchGap? Gap, TraceValueExpressionCompilationResult? Rejected, bool IsEditable);

/// <summary>Matches the Watch Expressions recorded in a hit with those of its statement in the current set. Values and the values at the right of lines both read the difference only from here.</summary>
internal static class ShownWatchExpressions
{
    /// <summary>
    /// The expressions of the hit and of the intent: the expressions of the intent in the order placed (recorded, not recorded, or rejected), then those that exist only in the record.
    /// </summary>
    /// <param name="withIntent">False for a Recording, which has no intent to compare with.</param>
    /// <remarks>
    /// A row of the current set applies to all statements of its Statement Start, but the binding report names only the statement of the row, so entries are matched by Statement Start.
    /// No report of the kind means no expressions in the intent (when the last one is removed, the whole kind disappears).
    /// </remarks>
    public static IReadOnlyList<ShownWatchExpression> Of(TraceHitEntry hit, RunProjectState project, int statementId, bool withIntent)
    {
        var recorded = hit.WatchExpressions;
        var status = project.ObservationConfigurationStatus;
        BindingReportSnapshot? report = null;
        if (withIntent)
        {
            status.Bindings.ByKind.TryGetValue(ObservationConfigurationKind.WatchExpression, out report);
        }

        if (report is null && recorded.Count == 0)
        {
            return [];
        }

        var expressions = new List<ShownWatchExpression>(recorded.Count + 1);
        if (report is not null)
        {
            foreach (var entry in report.Entries)
            {
                if (entry.Status != ObservationConfigurationEntryBindingStatus.Bound || entry.Expression is not { } expression
                    || !project.StatementStarts.AreSameStart(statementId, entry.StatementId))
                {
                    continue;
                }

                var isEditable = entry.StatementId == statementId;
                if (status.CompilationFeedback.ResultOf(statementId, expression) is { Status: not TraceValueExpressionCompilationStatus.Accepted } rejected)
                {
                    expressions.Add(new ShownWatchExpression(expression, null, null, rejected, isEditable));
                    continue;
                }

                var value = RecordedValueOf(recorded, expression);
                expressions.Add(new ShownWatchExpression(expression, value, value is null ? WatchGap.NotRecorded : null, null, isEditable));
            }
        }

        var intentCount = expressions.Count;
        foreach (var value in recorded)
        {
            var at = IndexOf(expressions, intentCount, value.Name);
            if (at < 0)
            {
                expressions.Add(new ShownWatchExpression(value.Name, value, withIntent ? WatchGap.NotWatched : null, null, IsEditable: false));
            }
            else if (expressions[at].Rejected is not null)
            {
                // Recorded before the rejection. The expression is still in the intent, so the value is a plain recorded value.
                expressions.Add(new ShownWatchExpression(value.Name, value, null, null, expressions[at].IsEditable));
            }
        }

        return expressions;
    }

    private static VariableNode? RecordedValueOf(IReadOnlyList<VariableNode> recorded, string expression)
    {
        foreach (var value in recorded)
        {
            if (value.Name == expression)
            {
                return value;
            }
        }

        return null;
    }

    private static int IndexOf(List<ShownWatchExpression> expressions, int count, string expression)
    {
        for (var i = 0; i < count; i++)
        {
            if (expressions[i].Expression == expression)
            {
                return i;
            }
        }

        return -1;
    }
}
