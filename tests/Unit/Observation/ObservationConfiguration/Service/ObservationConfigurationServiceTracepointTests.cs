using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>Verifies the form in which the trace of a row (Tracepoint) reaches the acceptance result and the bits sent to the debuggee (statement range, Invalid for duplicates, rows switched off, input validation).</summary>
/// <remarks><see cref="ObservationConfigurationServiceTests"/> owns the lifecycle common to all kinds, and <see cref="ObservationConfigurationBindingJudgeTests"/> owns the details of the binding rules.</remarks>
public sealed class ObservationConfigurationServiceTracepointTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task PutSetAsync_ShouldSendTheTracedStatements()
    {
        var service = CreateService(statementCount: 10, out var registry, out var sentMessages);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, 3).OnBuilder(), Row(ProjectStableKey, 7).OnBuilder()),
            TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        Assert.Equal([3, 7], registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows.Select(row => row.StatementId));
        Assert.Equal(0b1000_1000, EnabledBits(sentMessages));
    }

    [Fact]
    public async Task PutSetAsync_ShouldSucceed_WhenProjectStableKeyIsNotConnected()
    {
        var service = CreateService(statementCount: 10, out var registry, out _);

        var acceptance = await service.PutSetAsync(
            Default(Row("dev/debuggees/NotConnected", 3)),
            TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        Assert.Equal("dev/debuggees/NotConnected", Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).ProjectStableKey);
    }

    [Fact]
    public async Task PutSetAsync_ShouldReject_WhenStatementIdIsNegative()
    {
        var service = CreateService(statementCount: 10, out _, out _);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, -1)),
            TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidStatementId, Assert.Single(acceptance.ValidationErrors).Kind);
    }

    [Fact]
    public async Task PutSetAsync_ShouldReportUnbound_WhenStatementIdIsOutsideInstrumentationMap()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);
        var reports = CaptureReports(service);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, 10).OnBuilder(), Row(ProjectStableKey, 3).OnBuilder()),
            TestContext.Current.CancellationToken);

        var report = Assert.Single(reports);
        Assert.Same(report, Assert.Single(acceptance.BindingReports));
        Assert.Equal(ObservationConfigurationKind.Tracepoint, report.ObservationConfigurationKind);
        Assert.Equal(ProjectStableKey, report.ProjectStableKey);
        Assert.Equal(BuildId, report.BuildId);

        Assert.Collection(
            report.EntryResults,
            stale =>
            {
                Assert.Equal(10, stale.StatementId);
                Assert.Null(stale.Expression);
                Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, stale.Status);
                Assert.NotNull(stale.Reason);
            },
            live =>
            {
                Assert.Equal(3, live.StatementId);
                Assert.Null(live.Expression);
                Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, live.Status);
                Assert.Null(live.Reason);
            });
        Assert.Equal(0b1000, EnabledBits(sentMessages));
    }

    [Fact]
    public async Task PutSetAsync_ShouldReportInvalid_AndSendNoBit_WhenASetHasTwoRowsForTheSameStatement()
    {
        // This happens only through hand editing. Neither row is picked silently: both are Invalid and not sent.
        var service = CreateService(statementCount: 10, out _, out var sentMessages);
        var reports = CaptureReports(service);

        await service.PutSetAsync(
            Default(Row(ProjectStableKey, 3).OnBuilder(), Row(ProjectStableKey, 3, "payload").OnBuilder()),
            TestContext.Current.CancellationToken);

        var report = Assert.Single(reports, report => report.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint);
        Assert.Equal(2, report.EntryResults.Count);
        Assert.All(report.EntryResults, result =>
        {
            Assert.Equal(ObservationConfigurationEntryBindingStatus.Invalid, result.Status);
            Assert.NotNull(result.Reason);
        });
        Assert.Equal(0, EnabledBits(sentMessages));
    }

    [Fact]
    public async Task PutSetAsync_ShouldNotSendOrReport_ARowThatIsSwitchedOff()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);
        var reports = CaptureReports(service);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, 3, "payload").OnBuilder() with { Trace = TraceIntent.Of("payload") with { Enabled = false } }),
            TestContext.Current.CancellationToken);

        // For a row that is switched off, the expressions are not sent either. It does not appear in the report (Bound means "could be put into the form to send").
        Assert.True(acceptance.IsAccepted);
        Assert.Empty(reports);
        Assert.Equal(0, EnabledBits(sentMessages));
        Assert.Empty(Assert.Single(Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>()).ProjectSnapshots).WatchExpressions);
    }

    private static int EnabledBits(List<IProtocolMessage> sentMessages)
        => Assert.Single(Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>().Last().ProjectSnapshots).EnabledTracepointBits);

    private static List<ObservationConfigurationBindingReport> CaptureReports(ObservationConfigurationService service)
    {
        var reports = new List<ObservationConfigurationBindingReport>();
        service.BindingReported += reports.Add;
        return reports;
    }

    private static ObservationConfigurationService CreateService(
        int statementCount,
        out ObservationConfigurationRegistry registry,
        out List<IProtocolMessage> sentMessages)
    {
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithProject(BuildId, statementCount)
            .RegisterTo(repository);
        var messages = new List<IProtocolMessage>();
        sentMessages = messages;
        return ObservationServiceFactory.CreateObservationConfigurationService(repository, out registry, new CapturingObservationConfigurationMessageSender(messages));
    }
}
