using RealtimeDebugger.Tests.Fixtures;
using RealtimeDebugger.Tests.Fixtures.Observation;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Problems;

/// <summary>The contract of the storage location of Notices: a monotonic Sequence, stamping the wall-clock time, retention of the latest N, a reader for the difference, and the issue event.</summary>
public sealed class NoticeStoreTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-09-08T10:00:00+00:00");

    [Fact]
    public void Report_ShouldNumberSequentially_AndStampTime()
    {
        var store = ObservationServiceFactory.CreateNoticeStore(timeProvider: new ManualTimeProvider(At));

        var first = store.Report(NoticeKind.ObservationConfigurationRejected, projectStableKey: "src/App", entryId: "tp-a", revision: 3, detail: "InvalidWait at ...");
        var second = store.Report(NoticeKind.RegistrationRejected, runId: Guid.NewGuid());

        Assert.Equal((1L, 2L), (first.Sequence, second.Sequence));
        Assert.Equal(At, first.At);
        Assert.Equal(("src/App", "tp-a", 3L), (first.ProjectStableKey, first.EntryId, first.Revision));
        Assert.Equal([first, second], store.GetNotices());
    }

    [Fact]
    public void GetNotices_ShouldReturnOnlyNewerThanAfter()
    {
        var store = ObservationServiceFactory.CreateNoticeStore();
        for (var i = 0; i < 3; i++)
        {
            store.Report(NoticeKind.RegistrationRejected);
        }

        Assert.Equal([3L], store.GetNotices(afterSequence: 2).Select(notice => notice.Sequence));
        Assert.Empty(store.GetNotices(afterSequence: 3));
        Assert.Equal(3, store.GetNotices(afterSequence: 0).Count);
    }

    /// <summary>Retention is a ring of the latest N. The numbers of dropped ones are not closed up (a reader learns from the missing numbers that it missed some).</summary>
    [Fact]
    public void Report_ShouldDropOldest_WhenRetentionIsExceeded()
    {
        var store = ObservationServiceFactory.CreateNoticeStore(new DebuggerHostOptions { NoticeRetentionCount = 2 });

        for (var i = 0; i < 5; i++)
        {
            store.Report(NoticeKind.RegistrationRejected);
        }

        Assert.Equal([4L, 5L], store.GetNotices().Select(notice => notice.Sequence));
    }

    [Fact]
    public void Report_ShouldRaiseReported_WithTheStoredNotice()
    {
        var store = ObservationServiceFactory.CreateNoticeStore();
        var received = new List<Notice>();
        store.Reported += received.Add;

        var notice = store.Report(NoticeKind.RegistrationRejected, detail: "rejected");

        Assert.Equal(notice, Assert.Single(received));
        Assert.Equal(notice, Assert.Single(store.GetNotices()));
    }

    [Fact]
    public void Report_ShouldNotPropagateSubscriberFailure()
    {
        var store = ObservationServiceFactory.CreateNoticeStore();
        store.Reported += _ => throw new InvalidOperationException("subscriber failure");

        // A subscriber's exception does not propagate to the issuer (SafeEventRaiser). The issue itself succeeds, and it also remains in the reader.
        var notice = store.Report(NoticeKind.RegistrationRejected, detail: "rejected");

        Assert.Equal(notice, Assert.Single(store.GetNotices()));
    }

    /// <summary>An internal inconsistency can happen on every tick, so it is issued only once for the same site and the same run (it does not fill the ring). If the site or the run differs, it is issued separately.</summary>
    [Fact]
    public void ReportInternalInconsistency_ShouldReportOncePerSiteAndRun()
    {
        var store = ObservationServiceFactory.CreateNoticeStore();
        var runA = Guid.NewGuid();
        var runB = Guid.NewGuid();

        Assert.True(store.ReportInternalInconsistency("site", "first", runA));
        Assert.False(store.ReportInternalInconsistency("site", "again", runA));
        Assert.True(store.ReportInternalInconsistency("site", "other run", runB));
        Assert.True(store.ReportInternalInconsistency("other site", "other site", runA));

        Assert.All(store.GetNotices(), notice => Assert.Equal(NoticeKind.InternalInconsistency, notice.Kind));
        Assert.Equal(["site: first", "site: other run", "other site: other site"], store.GetNotices().Select(notice => notice.Detail));
    }
}
