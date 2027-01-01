using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;
using RealtimeDebugger.Tests.Fixtures;

namespace RealtimeDebugger.Tests.Integration.ControlApi;

/// <summary>A Watch Expression with an extent written, placed through the Control API, and the check that its value is on the hit.</summary>
internal static class ControlApiWatchExpressionExtent
{
    /// <summary>An expression that copies the first 3 elements of a sequence of 250 on every hit.</summary>
    public static readonly WatchExpressionDocument Numbers = new("payload.Collections.Numbers", new TraceValueExtent(Elements: 3));

    /// <summary>
    /// If a hit of the statement that has the expression values has arrived, checks its contents and returns true (false if not yet).
    /// The expression with an extent written copies elements (that there are more, and the total count, are told by the sequence state), and the expression of the same hit without an extent (<paramref name="summaryOnly"/>) has only the summary.
    /// </summary>
    public static bool HasHitWithElementsCopied(IEnumerable<RecordedTraceHit> hits, int statementId, string summaryOnly)
    {
        var hit = hits.LastOrDefault(hit => hit.StatementId == statementId && hit.WatchExpressions.Any(variable => variable.Name == summaryOnly));
        if (hit == null)
        {
            return false;
        }

        var numbers = hit.WatchExpressions.Single(variable => variable.Name == Numbers.Expression);
        Assert.Equal([("[0]", "0"), ("[1]", "1"), ("[2]", "2")], numbers.Children.Select(child => (child.Name, child.Summary)));
        Assert.Equal(new SequenceState(SequenceStatus.Taken, 250, More: true), numbers.Sequence);
        Assert.Empty(hit.WatchExpressions.Single(variable => variable.Name == summaryOnly).Children);
        return true;
    }
}
