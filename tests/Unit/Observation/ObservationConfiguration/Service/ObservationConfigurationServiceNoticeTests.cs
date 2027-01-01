using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>A rejected configuration operation also stays as a Notice with the same contents as the acceptance result (an accepted one does not). The target is project + set + statement, and the correlation is the Revision at the time of rejection.</summary>
public sealed class ObservationConfigurationServiceNoticeTests
{
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;

    [Fact]
    public async Task PutRowAsync_ShouldReportObservationConfigurationRejectedNotice_WhenValidationFails()
    {
        var ct = TestContext.Current.CancellationToken;
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(new ProcessRepository(), out _, notices: notices);
        Assert.True((await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3)), ct)).IsAccepted);

        var acceptance = await service.PutRowAsync("order-flow", WaitRow(ProjectStableKey, 3, TimeSpan.Zero), ct);

        Assert.False(acceptance.IsAccepted);
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.ObservationConfigurationRejected, notice.Kind);
        Assert.Equal((ProjectStableKey, "order-flow", 3), (notice.ProjectStableKey, notice.EntryId, notice.StatementId));
        Assert.Equal(acceptance.Revision, notice.Revision);
        Assert.Contains("InvalidWait", notice.Detail);
        Assert.Null(notice.RunId);
    }

    [Fact]
    public async Task RemoveRowAsync_ShouldReportObservationConfigurationRejectedNotice_WhenTheRowIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(new ProcessRepository(), out _, notices: notices);

        var acceptance = await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 4, ct);

        Assert.False(acceptance.IsAccepted);
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal((ProjectStableKey, ObservationSet.DefaultId, (int?)4, 0L), (notice.ProjectStableKey, notice.EntryId, notice.StatementId, notice.Revision));
        Assert.Contains("EntryNotFound", notice.Detail);
    }

    [Fact]
    public async Task PutSetAsync_ShouldReportObservationConfigurationRejectedNotice_WithoutProject_WhenTheSetIsInvalid()
    {
        var ct = TestContext.Current.CancellationToken;
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(new ProcessRepository(), out _, notices: notices);

        Assert.False((await service.PutSetAsync(Set("order-flow", Row("/bad/key", 3)), ct)).IsAccepted);

        // An operation on a set does not name a project.
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(((string?)null, "order-flow"), (notice.ProjectStableKey, notice.EntryId));
        Assert.Contains("InvalidProjectStableKey", notice.Detail);
    }

    [Fact]
    public async Task AcceptedOperations_ShouldNotReportNotice()
    {
        var ct = TestContext.Current.CancellationToken;
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(new ProcessRepository(), out _, notices: notices);

        Assert.True((await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), ct)).IsAccepted);
        Assert.True((await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, ct)).IsAccepted);

        Assert.Empty(notices.GetNotices());
    }

    /// <summary>A delivery exception (an absent peer does not throw, so this is an inconsistency in the binding or the conversion) is reported as an internal inconsistency, so that the binding is not read as "in effect". Once per run.</summary>
    [Fact]
    public async Task DeliveryFailure_ShouldReportInternalInconsistency_OncePerRun()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder().WithProject(Guid.NewGuid(), statementCount: 8, projectStableKey: ProjectStableKey).RegisterTo(repository);
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out _, new ThrowingSender(), notices);

        Assert.True((await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), ct)).IsAccepted);
        Assert.True((await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 4), ct)).IsAccepted);

        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.InternalInconsistency, notice.Kind);
        Assert.Equal(process.RunId, notice.RunId);
        Assert.Contains("not delivered", notice.Detail);
    }

    /// <summary>Configuration is sent only to registered projects, so a compilation result for an unknown build is an inconsistency. That it was discarded is reported as an internal inconsistency.</summary>
    [Fact]
    public void CompilationFeedbackForUnknownBuild_ShouldReportInternalInconsistency()
    {
        var repository = new ProcessRepository();
        var clientId = Guid.NewGuid();
        var process = new ObservedProcessBuilder().WithWebSocketClientId(clientId).WithProject(Guid.NewGuid(), statementCount: 8, projectStableKey: ProjectStableKey).RegisterTo(repository);
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out _, notices: notices);
        var unknownBuild = Guid.NewGuid();

        var feedback = service.ResolveAppliedReport(new RealtimeDebugger.Protocol.Messages.ObservationConfigurationAppliedMessage { BuildIdGuid = unknownBuild }, clientId);

        Assert.Null(feedback);
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal((NoticeKind.InternalInconsistency, process.RunId, unknownBuild), (notice.Kind, notice.RunId, notice.BuildId));
    }

    private sealed class ThrowingSender : RealtimeDebugger.Observation.Application.ObservationConfiguration.IObservationConfigurationMessageSender
    {
        public Task<bool> SendAsync(Guid clientId, RealtimeDebugger.Protocol.Messages.IProtocolMessage message, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("broken converter");
    }
}
