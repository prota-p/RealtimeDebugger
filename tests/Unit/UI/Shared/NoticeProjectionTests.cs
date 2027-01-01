using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Shared;

/// <summary>The rules for the lifetime and location of a Notice (ui/problems.md「問題の表示」 rule 2): it is tied to what it points to, and does not disappear with time.</summary>
public sealed class NoticeProjectionTests
{
    /// <summary>The rejection of a configuration operation is effective only while its Revision is the same as the current one. It disappears when the Revision advances (another change is accepted).</summary>
    [Fact]
    public void ObservationConfigurationRejections_ShouldBeEffective_OnlyWhileRevisionIsCurrent()
    {
        var notices = new[] { Rejected(1, revision: 3, "src/App"), Rejected(2, revision: 4, "src/App") };

        var atFour = NoticeProjection.ObservationConfigurationRejections(notices, currentRevision: 4);
        Assert.NotNull(atFour);
        Assert.Equal(2, atFour.Latest.Sequence);
        Assert.Equal(0, atFour.Others);

        Assert.Null(NoticeProjection.ObservationConfigurationRejections(notices, currentRevision: 5));
    }

    /// <summary>If there are several for the same destination, the latest one + the count of the rest. With a project given, only those for that project (Code); without, all of them (the Observation Set list).</summary>
    [Fact]
    public void ObservationConfigurationRejections_ShouldTakeLatest_AndFilterByProject()
    {
        var notices = new[] { Rejected(1, revision: 7, "src/App"), Rejected(2, revision: 7, "src/Lib"), Rejected(3, revision: 7, "src/App") };

        var app = NoticeProjection.ObservationConfigurationRejections(notices, currentRevision: 7, "src/App");
        Assert.NotNull(app);
        Assert.Equal(3, app.Latest.Sequence);
        Assert.Equal(1, app.Others);
        Assert.Equal([1L, 3L], app.All.Select(notice => notice.Sequence));

        var all = NoticeProjection.ObservationConfigurationRejections(notices, currentRevision: 7);
        Assert.NotNull(all);
        Assert.Equal(2, all.Others);

        Assert.Null(NoticeProjection.ObservationConfigurationRejections(notices, currentRevision: 7, "src/Other"));
    }

    /// <summary>A registration rejection is effective only while its run is alive. One not addressed to a run (rejection of a process) is addressed to the debugger and does not disappear.</summary>
    [Fact]
    public void Effective_ShouldKeepRegistrationRejection_WhileItsRunIsRunning()
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();
        var forRun = Registration(1, run.RunId);
        var forNoRun = Registration(2, runId: null);
        var forUnknownRun = Registration(3, Guid.NewGuid());

        Assert.Equal([1L, 2L], NoticeProjection.Effective([forRun, forNoRun, forUnknownRun], currentRevision: 0, [run]).Select(notice => notice.Sequence));

        run.MarkTerminated();
        Assert.Equal([2L], NoticeProjection.Effective([forRun, forNoRun, forUnknownRun], currentRevision: 0, [run]).Select(notice => notice.Sequence));
    }

    /// <summary>Resolving the destination: for a configuration rejection without a run, looks for a connected run by the project key (preferring runs that are alive), and goes as deep as the statement if it is in the Map.</summary>
    [Fact]
    public void Destination_ShouldResolveProjectKey_PreferringRunningRuns()
    {
        var terminated = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, 1, 1).Build();
        terminated.MarkTerminated();
        var running = new UiProjectStateBuilder().WithProjectStableKey("src/App").WithFile("A.cs").WithStatement(0, 1, 1).Build();
        var runs = new[] { terminated, running };

        var toStatement = NoticeProjection.Destination(Rejected(1, revision: 1, "src/App", statementId: 0), runs);
        Assert.Equal(new NoticeTarget(running.RunId, running.Projects.Single().BuildId, 0, 0), toStatement);

        var toProject = NoticeProjection.Destination(Rejected(2, revision: 1, "src/App", statementId: 99), runs);
        Assert.Equal(new NoticeTarget(running.RunId, running.Projects.Single().BuildId, null, null), toProject);

        Assert.Null(NoticeProjection.Destination(Rejected(3, revision: 1, "src/Other"), runs));
    }

    /// <summary>A Notice addressed to a run goes to that run (only the run if there is no project). Not resolved for an unknown run.</summary>
    [Fact]
    public void Destination_ShouldResolveRunId()
    {
        var run = new UiProjectStateBuilder().WithFile("A.cs").Build();

        Assert.Equal(new NoticeTarget(run.RunId, null, null, null), NoticeProjection.Destination(Registration(1, run.RunId), [run]));
        Assert.Null(NoticeProjection.Destination(Registration(2, Guid.NewGuid()), [run]));
    }

    /// <summary>
    /// The number of old Notices dropped by the retention limit is the number before the oldest remaining serial number (serial numbers are assigned from 1 without gaps, and the oldest are dropped first).
    /// The summary of the notice bar has it too, and says on hover "N other older notices were left out" (the destinations of the dropped ones are unknown, so they are not added to the count `+N`).
    /// </summary>
    [Fact]
    public void Dropped_ShouldCountNoticesBeforeTheOldestRetained()
    {
        Assert.Equal(0, NoticeProjection.Dropped([]));
        Assert.Equal(0, NoticeProjection.Dropped([Rejected(1, revision: 1, "src/App")]));

        Notice[] trimmed = [Rejected(6, revision: 1, "src/App"), Rejected(7, revision: 1, "src/App")];
        Assert.Equal(5, NoticeProjection.Dropped(trimmed));

        var digest = NoticeProjection.ObservationConfigurationRejections(trimmed, currentRevision: 1);
        Assert.NotNull(digest);
        Assert.Equal((1, 5L), (digest.Others, digest.Dropped));
        var tooltip = new RealtimeDebugger.UI.Text.EnglishUiText().NoticeTooltip(digest.All, digest.Dropped);
        Assert.Contains("5 older notice(s) were dropped", tooltip);
        Assert.DoesNotContain("dropped", new RealtimeDebugger.UI.Text.EnglishUiText().NoticeTooltip(digest.All, dropped: 0));
    }

    private static Notice Rejected(long sequence, long revision, string projectStableKey, int? statementId = null) =>
        new(sequence, DateTimeOffset.UnixEpoch.AddSeconds(sequence), NoticeKind.ObservationConfigurationRejected, null, null, projectStableKey, statementId, "tp-x", null, revision, "InvalidWait at ...");

    private static Notice Registration(long sequence, Guid? runId) =>
        new(sequence, DateTimeOffset.UnixEpoch.AddSeconds(sequence), NoticeKind.RegistrationRejected, runId, null, null, null, null, null, null, "map unreadable");
}
