using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.Observation.Problems;

/// <summary>The contract of the dispatcher: when there is no run that can hold the mark, it issues one Notice per destination × reason (it does not leave with only a log).</summary>
public sealed class UnrecordedObservationReporterTests
{
    [Fact]
    public void NotWrittenToSession_ForARunNoLongerKept_ShouldBecomeANoticeToThatRun_Once()
    {
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var reporter = ObservationServiceFactory.CreateUnrecordedObservationReporter(notices);
        var runId = Guid.NewGuid();
        var buildId = Guid.NewGuid();

        reporter.ReportNotWrittenToSession(runId, buildId, "App", "trace-log writer stopped");
        reporter.ReportNotWrittenToSession(runId, buildId, "App", "trace-log writer stopped");

        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal((NoticeKind.ObservationNotRecorded, runId, buildId), (notice.Kind, notice.RunId, notice.BuildId));
    }

    [Fact]
    public void ForConnection_WithoutProcessRegistration_ShouldBeANoticePerReason()
    {
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var reporter = ObservationServiceFactory.CreateUnrecordedObservationReporter(notices);
        var clientId = Guid.NewGuid();

        reporter.ReportForConnection(clientId, Unrecorded(UnrecordedObservationReason.UnknownMessage), "a message was dropped.");
        reporter.ReportForConnection(clientId, Unrecorded(UnrecordedObservationReason.UnknownMessage), "a message was dropped.");
        reporter.ReportForConnection(clientId, Unrecorded(UnrecordedObservationReason.TickProcessingFailed), "the loop stopped.");

        Assert.Equal(2, notices.GetNotices().Count);
        Assert.All(notices.GetNotices(), notice => Assert.Equal((NoticeKind.ObservationNotRecorded, (Guid?)null), (notice.Kind, notice.RunId)));
    }

    private static UnrecordedObservation Unrecorded(UnrecordedObservationReason reason)
        => new(reason, BuildId: null, ProjectName: null, FirstTickSeq: null);
}
