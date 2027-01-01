using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Support.ObservationRunStoreInputs;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>The rules that match facts of configuration (binding reports, compile feedback) to the projects of runs. Locks them in by building arrival orders and destinations by hand.</summary>
public sealed class ObservationRunStoreObservationConfigurationStatusTests
{
    /// <summary>Binding reports are per build. The same report is put on the projects of all runs that have the same build (no aggregation semantics are invented).</summary>
    [Fact]
    public void ApplyBindingReport_ShouldReachEveryRunSharingTheBuild()
    {
        var otherRunId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyRegistration(Registration(runId: otherRunId));

        var change = store.ApplyBindingReport(Binding(ObservationConfigurationKind.Tracepoint, revision: 1, Bound(statementId: 0), Unbound(statementId: 99)));

        Assert.Equal(ObservationChangeKind.BindingReported, change.Kind);
        Assert.Equal(BuildId, change.BuildId);
        foreach (var runId in new[] { RunId, otherRunId })
        {
            var bindings = store.FindRun(runId)!.FindProject(BuildId)!.ObservationConfigurationStatus.Bindings;
            Assert.Equal(1, bindings.UnboundCount);
            Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(bindings.ByStatement[0]).Status);
            Assert.False(bindings.ByStatement.ContainsKey(99));
        }
    }

    /// <summary>A report can arrive before the registration (the order of firing is not guaranteed). It is matched to projects that appear later too.</summary>
    [Fact]
    public void ApplyBindingReport_ShouldBeAppliedToProjectsRegisteredLater()
    {
        var store = new ObservationRunStore();
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.WaitPoint, revision: 3, Bound(statementId: 0)));

        store.ApplyRegistration(Registration());

        Assert.Equal(3, Project(store).ObservationConfigurationStatus.Bindings.ByKind[ObservationConfigurationKind.WaitPoint].Revision);
    }

    /// <summary>The revision increases monotonically per kind. A report of an old revision (out of order) is discarded, and reports of different kinds are held independently.</summary>
    [Fact]
    public void ApplyBindingReport_ShouldKeepLatestRevisionPerKind()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.Tracepoint, revision: 2, Bound(statementId: 0)));
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.WaitPoint, revision: 1, Unbound(statementId: 42)));

        store.ApplyBindingReport(Binding(ObservationConfigurationKind.Tracepoint, revision: 1, Unbound(statementId: 7)));

        var bindings = Project(store).ObservationConfigurationStatus.Bindings;
        Assert.Equal(2, bindings.ByKind[ObservationConfigurationKind.Tracepoint].Revision);
        Assert.Equal(1, bindings.ByKind[ObservationConfigurationKind.WaitPoint].Revision);
        Assert.Equal(1, bindings.UnboundCount);
    }

    /// <summary>An empty report = there are no more entries of that kind. Removes the whole kind and leaves neither marks nor index (the full circle when all entries are removed). An empty report of an unknown kind is ignored.</summary>
    [Fact]
    public void ApplyBindingReport_ShouldClearKind_WhenReportIsEmpty()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.Tracepoint, revision: 1, Bound(statementId: 0), Unbound(statementId: 99)));
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.WaitPoint, revision: 1, Bound(statementId: 0)));

        store.ApplyBindingReport(Binding(ObservationConfigurationKind.Tracepoint, revision: 2));

        var bindings = Project(store).ObservationConfigurationStatus.Bindings;
        Assert.False(bindings.ByKind.ContainsKey(ObservationConfigurationKind.Tracepoint));
        Assert.Same(Assert.Single(bindings.ByKind[ObservationConfigurationKind.WaitPoint].Entries), Assert.Single(bindings.ByStatement[0]));
        Assert.Equal(0, bindings.UnboundCount);

        // An empty report of an unknown kind (entries removed before the subscription) does not change the state.
        var before = Project(store).ObservationConfigurationStatus.Bindings;
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.WatchExpression, revision: 3));
        Assert.Same(before, Project(store).ObservationConfigurationStatus.Bindings);
    }

    /// <summary>Compile feedback is addressed to run × build. Not delivered to another run of the same build (unlike binding, not shared).</summary>
    [Fact]
    public void ApplyCompilationFeedback_ShouldReachOnlyTheAddressedRun()
    {
        var otherRunId = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyRegistration(Registration(runId: otherRunId));

        var change = store.ApplyCompilationFeedback(Feedback(RunId, revision: 1, Compiled(0, "order.Total")));

        Assert.NotNull(change);
        Assert.Equal((ObservationChangeKind.CompilationFeedbackReceived, RunId, BuildId), (change.Kind, change.RunId, change.BuildId));
        Assert.NotNull(Project(store).ObservationConfigurationStatus.CompilationFeedback.ResultOf(0, "order.Total"));
        Assert.Null(store.FindRun(otherRunId)!.FindProject(BuildId)!.ObservationConfigurationStatus.CompilationFeedback.ResultOf(0, "order.Total"));
    }

    /// <summary>Feedback without a destination (an unknown run) and feedback of an old revision are discarded (null; no notification).</summary>
    [Fact]
    public void ApplyCompilationFeedback_ShouldDropUnknownTargetAndStaleRevision()
    {
        var store = new ObservationRunStore();
        Assert.Null(store.ApplyCompilationFeedback(Feedback(RunId, revision: 1, Compiled(0, "x"))));

        store.ApplyRegistration(Registration());
        Assert.NotNull(store.ApplyCompilationFeedback(Feedback(RunId, revision: 2, Compiled(0, "x"))));

        Assert.Null(store.ApplyCompilationFeedback(Feedback(RunId, revision: 1, Compiled(0, "old"))));
        Assert.Equal(2, Project(store).ObservationConfigurationStatus.CompilationFeedback.Revision);
        Assert.Null(Project(store).ObservationConfigurationStatus.CompilationFeedback.ResultOf(0, "old"));
    }

    /// <summary>Binding and feedback are separate fields of the same container (`ObservationConfigurationStatus`). Replacing one does not clear the other.</summary>
    [Fact]
    public void ApplyCompilationFeedback_ShouldNotDisturbBindings()
    {
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration());
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.WatchExpression, revision: 1, new BindingEntrySnapshot(0, "order.Total", ObservationConfigurationEntryBindingStatus.Bound, null)));

        store.ApplyCompilationFeedback(Feedback(RunId, revision: 1, Compiled(0, "order.Total")));
        store.ApplyBindingReport(Binding(ObservationConfigurationKind.Tracepoint, revision: 2, Bound(statementId: 0)));

        var facts = Project(store).ObservationConfigurationStatus;
        Assert.Equal(2, facts.Bindings.ByKind[ObservationConfigurationKind.Tracepoint].Revision);
        Assert.Equal(1, facts.Bindings.ByKind[ObservationConfigurationKind.WatchExpression].Revision);
        Assert.NotNull(facts.CompilationFeedback.ResultOf(0, "order.Total"));
    }

    private static RunProjectState Project(ObservationRunStore store) => store.FindRun(RunId)!.FindProject(BuildId)!;

    private static ObservationConfigurationAppliedReport Feedback(Guid runId, long revision, params TraceValueExpressionCompilationResult[] results) =>
        new(runId, BuildId, "src/App", revision, 0, results);

    private static TraceValueExpressionCompilationResult Compiled(int statementId, string expression) =>
        new(statementId, expression, TraceValueExpressionCompilationStatus.Accepted, string.Empty);

    private static BindingReportSnapshot Binding(ObservationConfigurationKind kind, long revision, params BindingEntrySnapshot[] entries) =>
        new(kind, revision, ProjectStableKey: "src/App", BuildId, entries);

    private static BindingEntrySnapshot Bound(int statementId) =>
        new(statementId, Expression: null, ObservationConfigurationEntryBindingStatus.Bound, Reason: null);

    private static BindingEntrySnapshot Unbound(int statementId) =>
        new(statementId, Expression: null, ObservationConfigurationEntryBindingStatus.Unbound, Reason: "statement not in map");
}
