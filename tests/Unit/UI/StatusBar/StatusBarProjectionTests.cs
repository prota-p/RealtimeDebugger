using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Unit.UI.Support.UiProjectStateBuilder;

namespace RealtimeDebugger.Tests.Unit.UI.StatusBar;

/// <summary>The rules of the status bar totals. Held, loss, and configuration problems are totals of all runs, and the Focus is shown resolved to names. The numbers are the exact current numbers (ui/problems.md「問題の表示」 rule 4).</summary>
public sealed class StatusBarProjectionTests
{
    private static readonly IReadOnlyList<Notice> NoNotices = [];

    /// <summary>config = Unbound + Invalid + compile rejections + persistence failures. Only those that point to a statement in the Map (Invalid, compile rejections) can be jumped to.</summary>
    [Fact]
    public void Build_ShouldCountObservationConfigurationProblems_AndCollectJumpableTargets()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithBinding(ObservationConfigurationKind.Tracepoint, Bound(0), Unbound(42), Invalid(1))
            .WithBinding(ObservationConfigurationKind.WatchExpression, Bound(0, "a"), Bound(0, "b"))
            .WithCompilationFeedback(
                new TraceValueExpressionCompilationResult(0, "a", TraceValueExpressionCompilationStatus.Accepted, string.Empty),
                new TraceValueExpressionCompilationResult(0, "b", TraceValueExpressionCompilationStatus.ParseError, "bad"))
            .Build();
        var project = run.Projects.Single();
        var configuration = ObservationConfigurationState.Empty.WithPersistence(new ObservationConfigurationPersistenceState("f.json",
            new ObservationConfigurationPersistenceFailure(ObservationConfigurationPersistenceFailureKind.Save, "disk full", DateTimeOffset.UnixEpoch)));

        var view = StatusBarProjection.Build([run], configuration, NoNotices, CreateFocus());

        Assert.Equal(4, view.ObservationConfigurationProblems);
        Assert.Equal(
            [new StatementTarget(run.RunId, project.BuildId, 0, 1), new StatementTarget(run.RunId, project.BuildId, 0, 0)],
            view.ObservationConfigurationTargets);
    }

    /// <summary>notices = the number of effective Notices (for configuration rejections, only those of the current Revision). The jump goes to the latest destination.</summary>
    [Fact]
    public void Build_ShouldCountEffectiveNotices_AndResolveTheLatest()
    {
        var run = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, 1, 1).Build();
        var configuration = ObservationConfigurationState.Empty.WithSnapshot(new ObservationConfigurationSnapshot(5, AcceptedObservationConfiguration.Empty));
        var notices = new[]
        {
            new Notice(1, DateTimeOffset.UnixEpoch, NoticeKind.ObservationConfigurationRejected, null, null, "src/App", 0, "tp", null, 4, "stale"),
            new Notice(2, DateTimeOffset.UnixEpoch, NoticeKind.ObservationConfigurationRejected, null, null, "src/App", 0, "tp", null, 5, "current"),
        };

        var view = StatusBarProjection.Build([run], configuration, notices, CreateFocus());

        Assert.Equal(1, view.Notices);
        Assert.Equal(new NoticeTarget(run.RunId, run.Projects.Single().BuildId, 0, 0), view.LatestNotice);
    }
    [Fact]
    public void Build_ShouldSumHeldAndLossAcrossRuns_AndCountRunningRuns()
    {
        var running = new UiProjectStateBuilder()
            .WithFile("A.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 2)
            .WithHeldLimits(statementId: 0, 300)
            .WithHeld(statementId: 1, 7, 8)
            .Build();
        var terminated = new UiProjectStateBuilder()
            .WithFile("B.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1)
            .WithHeld(statementId: 0)
            .Build();
        terminated.MarkTerminated();
        terminated.Projects.Single().AddLoss(5);

        var view = StatusBarProjection.Build([running, terminated], ObservationConfigurationState.Empty, NoNotices, CreateFocus());

        Assert.Equal(1, view.RunningRuns);
        Assert.Equal(2, view.TotalRuns);
        Assert.Equal(5, view.Loss);
        Assert.Null(view.Focus);
        // Clicking visits only statements held infinitely (statement 0, waiting finitely, is not included). The numbers are totals of threads over all runs, with infinite and finite apart.
        Assert.Equal(2, view.Held.Count);
        Assert.Equal(new HeldTarget(running.RunId, running.Projects.Single().BuildId, FileIndex: 0, StatementId: 1, Threads: 2, DateTimeOffset.UnixEpoch), view.Held[0]);
        Assert.Equal(terminated.RunId, view.Held[1].RunId);
        Assert.Equal((3, 1), (view.HeldThreads, view.HeldFiniteThreads));
    }

    /// <summary>A loss of the whole run has no count, so it is not added to the loss number but given as the number of runs whose record is not complete.</summary>
    [Fact]
    public void Build_ShouldCountIncompleteRuns_WithoutAddingToLoss()
    {
        var incomplete = new UiProjectStateBuilder().WithFile("A.cs").WithStatement(fileIndex: 0, startLine: 1, endLine: 1).Build();
        incomplete.ApplyUnrecorded([new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, Guid.NewGuid(), null, 5)]);
        var complete = new UiProjectStateBuilder().WithFile("B.cs").WithStatement(fileIndex: 0, startLine: 1, endLine: 1).Build();

        var view = StatusBarProjection.Build([incomplete, complete], ObservationConfigurationState.Empty, NoNotices, CreateFocus());

        Assert.Equal(1, view.IncompleteRuns);
        Assert.Equal(0, view.Loss);
    }

    [Fact]
    public void Build_ShouldResolveFocusToNames()
    {
        var run = new UiProjectStateBuilder().WithFile("Worker.cs").AtTick(42).Build();
        var project = run.Projects.Single();
        var focus = CreateFocus();
        focus.SelectFile(run.RunId, project.BuildId, fileIndex: 0);
        focus.SelectStatement(3);

        var view = StatusBarProjection.Build([run], ObservationConfigurationState.Empty, NoNotices, focus);

        Assert.NotNull(view.Focus);
        var summary = view.Focus;
        Assert.Equal("ConsoleApp1", summary.RunLabel);
        Assert.Equal("Worker.cs", summary.FileName);
        Assert.Null(summary.MethodName);
        Assert.Equal(3, summary.StatementId);
        Assert.Equal(42UL, summary.TickSeq);
    }

    /// <summary>The Focus is shown next to the file, so the method name is in the short form (ui/overview.md「全体レイアウト」).</summary>
    [Fact]
    public void Build_ShouldShortenFocusedMethodName()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("BlueEnemyTank.cs")
            .WithMethod(fileIndex: 0, "UnityDebuggee.BlueEnemyTank.TakeHit(Shell)", statementId: 0)
            .WithMethod(fileIndex: 0, "UnityDebuggee.BlueEnemyTank.Jolt()", statementId: 1)
            .AtTick(42)
            .Build();
        var project = run.Projects.Single();
        var focus = CreateFocus();
        focus.SelectMethod(run.RunId, project.BuildId, fileIndex: 0, methodIndex: 0);

        var summary = StatusBarProjection.Build([run], ObservationConfigurationState.Empty, NoNotices, focus).Focus;

        Assert.Equal(("BlueEnemyTank.cs", "TakeHit(Shell)"), (summary!.FileName, summary.MethodName));
    }

    /// <summary>If the run the Focus points to does not exist (yet / any more), it is shown as no Focus. Does not crash.</summary>
    [Fact]
    public void Build_ShouldReportNoFocus_WhenFocusedRunIsUnknown()
    {
        var focus = CreateFocus();
        focus.SelectFile(Guid.NewGuid(), Guid.NewGuid(), fileIndex: 0);

        Assert.Null(StatusBarProjection.Build([], ObservationConfigurationState.Empty, NoNotices, focus).Focus);
    }

    private static FocusState CreateFocus() => new(NullLogger<FocusState>.Instance);
}
