using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Values;

/// <summary>
/// How Values answers: the value shown is the answer as of the viewed tick, and is not substituted by a value recorded earlier (ui/overview.md「Values の意味論」).
/// If the value of the last execution was not recorded, says so without showing a value, and indicates where the last recorded value is.
/// </summary>
public sealed class ValuesProjectionAnswerTests
{
    /// <summary>Ran without recording after a value was recorded (after the Tracepoint was removed): does not show the earlier value, and tells the tick of the last execution and the tick of the last recorded value.</summary>
    [Fact]
    public void Build_ShouldNotShowAnEarlierValue_WhenTheStatementRanLaterWithoutRecording()
    {
        var run = Builder().WithLatestValue(0, tickSeq: 150, threadId: 1, Node("count", "3")).WithStatementHitAt(0, 180).Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(ValuesState.NotRecorded, view.State);
        Assert.Null(view.Header);
        Assert.Empty(view.Roots);
        Assert.Equal(180UL, view.NotRecorded!.LastRunTickSeq);
        Assert.Equal(150UL, view.NotRecorded.LastRecordedTickSeq);
    }

    /// <summary>If a value was recorded at the tick of the last execution, shows the value (does not look at whether the Tracepoint still exists).</summary>
    [Fact]
    public void Build_ShouldShowTheValue_WhenTheLastRunWasRecorded()
    {
        var run = Builder().WithLatestValue(0, tickSeq: 150, threadId: 1, Node("count", "3")).WithStatementHitAt(0, 150).Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Equal(ValuesState.Recorded, view.State);
        Assert.Null(view.NotRecorded);
        Assert.Equal(["count"], view.Roots.Select(root => root.Node.Name));
    }

    /// <summary>The same answer for a Recording (it has no intent, so it tells only the fact without the reason).</summary>
    [Fact]
    public void Build_ShouldAnswerTheSameWay_ForRecordings()
    {
        var run = Builder().WithLatestValue(0, tickSeq: 150, threadId: 1, Node("count", "3")).WithStatementHitAt(0, 180).Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: false, isRecording: true);

        Assert.Equal(ValuesState.NotRecorded, view.State);
    }

    /// <summary>
    /// If no window is passed, there is no way to the last recorded value, and only the tick is told (a hit that is not in the window cannot be selected).
    /// </summary>
    [Fact]
    public void Build_ShouldOfferTheLastRecordedHit_OnlyWhenItIsInTheWindow()
    {
        var run = Builder().WithLatestValue(0, tickSeq: 150, threadId: 1, Node("count", "3")).WithStatementHitAt(0, 180).Build();

        var view = ValuesProjection.Build(run, Project(run), 0, isLiveRunRunning: true);

        Assert.Null(view.NotRecorded!.LastRecorded);
    }

    /// <summary>
    /// Statements with the same start (get and init of a record) are compared as a group: if only get ran without recording after init recorded a value, it is "not recorded";
    /// if it did not run, the value of init is shown (does not hide a recorded value by comparing per statement).
    /// </summary>
    [Fact]
    public void Build_ShouldCompareWithinTheStatementsOfTheSameStart()
    {
        var recorded = SameStart().WithLatestValue(1, tickSeq: 150, threadId: 1, Node("value", "rtd")).WithStatementHitAt(1, 150).Build();
        var ranLater = SameStart().WithLatestValue(1, tickSeq: 150, threadId: 1, Node("value", "rtd")).WithStatementHitAt(1, 150).WithStatementHitAt(0, 180).Build();

        Assert.Equal(ValuesState.Recorded, ValuesProjection.Build(recorded, Project(recorded), statementId: 0, isLiveRunRunning: true).State);
        var view = ValuesProjection.Build(ranLater, Project(ranLater), statementId: 0, isLiveRunRunning: true);
        Assert.Equal(ValuesState.NotRecorded, view.State);
        Assert.Equal(180UL, view.NotRecorded!.LastRunTickSeq);
    }

    private static UiProjectStateBuilder Builder() =>
        new UiProjectStateBuilder().WithFile("Worker.cs").WithStatement(fileIndex: 0, startLine: 4, endLine: 4).AtTick(200);

    private static UiProjectStateBuilder SameStart() =>
        new UiProjectStateBuilder()
            .WithFile("User.cs")
            .WithMethod(fileIndex: 0, "App.User.Name.get", statementId: 0)
            .WithMethod(fileIndex: 0, "App.User.Name.init", statementId: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16, methodIndex: 0)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2, startColumn: 5, endColumn: 16, methodIndex: 1)
            .AtTick(200);

    private static RunProjectState Project(RunState run) => run.Projects.Single();

    private static VariableNode Node(string name, string summary) => new(name, "T", summary, VariableKind.Primitive, []);
}
