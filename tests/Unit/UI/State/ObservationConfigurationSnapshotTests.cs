using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The replacement rules of the snapshots around configuration: the intent that belongs to no run (<see cref="ObservationConfigurationState"/>), and the compile feedback of run × project (<see cref="ProjectCompilationFeedback"/>).</summary>
public sealed class ObservationConfigurationSnapshotTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>The intent is monotonic by Revision. An old snapshot that arrives out of order, and the same snapshot carried twice by the initial sync and an event, are discarded (returns itself).</summary>
    [Fact]
    public void ObservationConfigurationState_ShouldKeepNewerSnapshot_AndIgnoreOlder()
    {
        var newer = Snapshot(revision: 5);
        var state = ObservationConfigurationState.Empty.WithSnapshot(newer);

        Assert.Same(state, state.WithSnapshot(Snapshot(revision: 4)));
        Assert.Same(state, state.WithSnapshot(Snapshot(revision: 5)));
        Assert.Equal(6, state.WithSnapshot(Snapshot(revision: 6)).Snapshot.Revision);
    }

    /// <summary>The persistence state has no revision. Always replaced with the value that arrived (it disappears in the order failure → resolved).</summary>
    [Fact]
    public void ObservationConfigurationState_ShouldReplacePersistence()
    {
        var failed = new ObservationConfigurationPersistenceState("/repo/.rtd/config/configuration.json",
            new ObservationConfigurationPersistenceFailure(ObservationConfigurationPersistenceFailureKind.Save, "disk full", DateTimeOffset.UnixEpoch));
        var state = ObservationConfigurationState.Empty.WithPersistence(failed);
        Assert.Equal(ObservationConfigurationPersistenceFailureKind.Save, state.Persistence.LastFailure!.Kind);

        var cleared = state.WithPersistence(failed with { LastFailure = null });
        Assert.Null(cleared.Persistence.LastFailure);
        Assert.True(cleared.Persistence.IsEnabled);
    }

    /// <summary>Feedback can be looked up by (statement, expression). An old revision is discarded, and the same revision replaces.</summary>
    [Fact]
    public void ProjectCompilationFeedback_ShouldIndexByStatementAndExpression_AndKeepLatestRevision()
    {
        var first = ProjectCompilationFeedback.None.With(Feedback(revision: 2,
            Result(0, "order.Total", TraceValueExpressionCompilationStatus.Accepted),
            Result(0, "missing", TraceValueExpressionCompilationStatus.UnknownVariable, "missing is not captured")));

        Assert.Equal(2, first.Revision);
        Assert.Equal(TraceValueExpressionCompilationStatus.Accepted, first.ResultOf(0, "order.Total")!.Status);
        Assert.Equal("missing is not captured", first.ResultOf(0, "missing")!.ErrorSummary);
        Assert.Null(first.ResultOf(1, "order.Total"));

        Assert.Same(first, first.With(Feedback(revision: 1, Result(0, "stale", TraceValueExpressionCompilationStatus.Accepted))));

        var replaced = first.With(Feedback(revision: 3, Result(0, "order.Total", TraceValueExpressionCompilationStatus.ParseError, "bad")));
        Assert.Equal(3, replaced.Revision);
        Assert.Single(replaced.Results);
        Assert.Null(replaced.ResultOf(0, "missing"));
    }

    private static ObservationConfigurationSnapshot Snapshot(long revision) =>
        new(revision, AcceptedObservationConfiguration.Empty);

    private static ObservationConfigurationAppliedReport Feedback(long revision, params TraceValueExpressionCompilationResult[] results) =>
        new(RunId, BuildId, "src/App", revision, 0, results);

    private static TraceValueExpressionCompilationResult Result(int statementId, string expression, TraceValueExpressionCompilationStatus status, string errorSummary = "") =>
        new(statementId, expression, status, errorSummary);
}
