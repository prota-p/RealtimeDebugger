using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Latest state of the Watch Expression compile feedback of one project (run × build). (statement, expression) → the compile result of the debuggee.
/// </summary>
/// <remarks>
/// A separate gate from binding (tying to the Map on the debugger side); it arrives asynchronously in the Applied Report (<see cref="ObservationConfigurationAppliedReport"/>) after a round trip to the debuggee. It is a replacement of an immutable value, and
/// feedback of an old <c>Revision</c> (out of order) is discarded. The Projection matches it with the Watch Expression entries of the binding by <c>(StatementId, Expression)</c>.
/// </remarks>
internal sealed class ProjectCompilationFeedback
{
    public static readonly ProjectCompilationFeedback None = new(revision: -1, new Dictionary<(int, string), TraceValueExpressionCompilationResult>());

    private ProjectCompilationFeedback(long revision, IReadOnlyDictionary<(int StatementId, string Expression), TraceValueExpressionCompilationResult> results)
    {
        Revision = revision;
        Results = results;
    }

    /// <summary>The Revision of the Observation Configuration this feedback judged. -1 for None.</summary>
    public long Revision { get; }

    public IReadOnlyDictionary<(int StatementId, string Expression), TraceValueExpressionCompilationResult> Results { get; }

    public TraceValueExpressionCompilationResult? ResultOf(int statementId, string expression) =>
        Results.TryGetValue((statementId, expression), out var result) ? result : null;

    /// <summary>The new state with the feedback taken in. Returns itself if the revision is old.</summary>
    public ProjectCompilationFeedback With(ObservationConfigurationAppliedReport feedback)
    {
        if (feedback.Revision < Revision)
        {
            return this;
        }

        var results = new Dictionary<(int, string), TraceValueExpressionCompilationResult>(feedback.WatchExpressionResults.Count);
        foreach (var result in feedback.WatchExpressionResults)
        {
            // The same (statement, expression) is never duplicated (a duplicate runtime key becomes Invalid at binding and is not sent), but even if it comes, the last one wins and nothing breaks.
            results[(result.StatementId, result.Expression)] = result;
        }

        return new ProjectCompilationFeedback(feedback.Revision, results);
    }
}
