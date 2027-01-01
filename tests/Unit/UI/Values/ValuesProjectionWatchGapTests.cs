using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>How the `Watch` group of Values shows the difference between the shown hit and the current set: expressions added and removed after the hit, their order, and when there is nothing to compare with.</summary>
public sealed class ValuesProjectionWatchGapTests
{
    /// <summary>
    /// Expressions added and removed after the hit: those of the current intent in the order placed (one the hit was recorded without is a name-only row that can be edited), then those only in the record, with their values.
    /// An expression that is in both has no gap.
    /// </summary>
    [Fact]
    public void Build_ShouldShowHowTheHitDiffersFromTheCurrentSet()
    {
        var run = Builder()
            .WithBinding(
                ObservationConfigurationKind.WatchExpression,
                UiProjectStateBuilder.Bound(statementId: 0, expression: "added.First"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "kept"),
                UiProjectStateBuilder.Bound(statementId: 0, expression: "added.Last"))
            .WithLatestHit(0, [Node("count", "3")], [Node("removed", "1"), Node("kept", "2")])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(
            [
                ("added.First", WatchGap.NotRecorded, true, true, ""),
                ("kept", null, false, true, "2"),
                ("added.Last", WatchGap.NotRecorded, true, true, ""),
                ("removed", WatchGap.NotWatched, false, false, "1"),
                ("count", (WatchGap?)null, false, false, "3"),
            ],
            view.Roots.Select(root => (root.Expression, root.WatchGap, root.IsBeforeHit, root.IsEditable, root.Node.Summary)));
        Assert.Equal(view, ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true));
    }

    /// <summary>
    /// When the project has no report of expressions at all, or only for another statement, the statement has no expressions in the intent, so what the hit recorded is no longer watched
    /// (removing the last expression of the project removes the whole report).
    /// </summary>
    [Fact]
    public void Build_ShouldTreatRecordedExpressionsAsNotWatched_WhenTheIntentHasNone()
    {
        var without = Builder().WithLatestHit(0, [], [Node("order.Total", "9.5")]).Build();
        var other = Builder()
            .WithStatement(fileIndex: 0, startLine: 5, endLine: 5)
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 1, expression: "order.Total"))
            .WithLatestHit(0, [], [Node("order.Total", "9.5")])
            .Build();

        foreach (var run in new[] { without, other })
        {
            var root = Assert.Single(ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true).Roots);
            Assert.Equal((WatchGap.NotWatched, "9.5", false), (root.WatchGap!.Value, root.Node.Summary, root.IsEditable));
        }
    }

    /// <summary>A Recording has no intent to compare with: only the recorded expressions, in recorded order, without a gap.</summary>
    [Fact]
    public void Build_ShouldNotCompareWithTheCurrentSet_InARecording()
    {
        var run = Builder()
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "added"), UiProjectStateBuilder.Bound(statementId: 0, expression: "b"))
            .WithLatestHit(0, [], [Node("a", "1"), Node("b", "2")])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: false, isRecording: true);

        Assert.Equal([("a", null, false), ("b", (WatchGap?)null, false)], view.Roots.Select(root => (root.Expression, root.WatchGap, root.IsEditable)));
    }

    /// <summary>
    /// A row of the current set applies to all statements of its Statement Start, while its report names only the statement of the row. A hit of another statement of the start is compared with that row
    /// (what is recorded there is not taken for removed). The row cannot be edited from the other statement.
    /// </summary>
    [Fact]
    public void Build_ShouldCompareWithTheRowOfTheSameStatementStart()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("User.cs")
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16)
            .AtTick(200)
            .WithBinding(ObservationConfigurationKind.WatchExpression, UiProjectStateBuilder.Bound(statementId: 0, expression: "value"), UiProjectStateBuilder.Bound(statementId: 0, expression: "added"))
            .WithLatestHit(1, [], [Node("value", "rtd")])
            .Build();

        var view = ValuesProjection.Build(run, Project(run), statementId: 0, isLiveRunRunning: true);

        Assert.Equal(1, view.Header!.StatementId);
        Assert.Equal([("value", null, false), ("added", (WatchGap?)WatchGap.NotRecorded, false)], view.Roots.Select(root => (root.Expression, root.WatchGap, root.IsEditable)));
    }

    private static UiProjectStateBuilder Builder() =>
        new UiProjectStateBuilder().WithFile("Worker.cs").WithStatement(fileIndex: 0, startLine: 4, endLine: 4).AtTick(200);

    private static RunProjectState Project(RunState run) => run.Projects.Single();

    private static VariableNode Node(string name, string summary) => new(name, "T", summary, VariableKind.Primitive, []);
}
