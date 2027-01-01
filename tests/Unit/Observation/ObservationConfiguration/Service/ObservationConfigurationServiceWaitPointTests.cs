using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>Verifies the wait of a row (WaitPoint) (the contract of the Wait value, the wire conversion).</summary>
/// <remarks><see cref="ObservationConfigurationServiceTests"/> owns the lifecycle common to all kinds (the observation configuration ledger, reapplication, pruning of the judged revision).</remarks>
public sealed class ObservationConfigurationServiceWaitPointTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task PutSetAsync_ShouldStoreFiniteAndInfiniteWaits()
    {
        var service = CreateService(statementCount: 10, out var registry, out _);

        await service.PutSetAsync(
            Default(
                WaitRow(ProjectStableKey, 3, TimeSpan.FromMilliseconds(250)),
                WaitRow(ProjectStableKey, 7, Timeout.InfiniteTimeSpan)),
            TestContext.Current.CancellationToken);

        Assert.Equal(
            [TimeSpan.FromMilliseconds(250), Timeout.InfiniteTimeSpan],
            registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows.Select(row => row.Wait));
    }

    public static TheoryData<TimeSpan> InvalidWaits => new()
    {
        TimeSpan.Zero,
        TimeSpan.FromMilliseconds(-5),
        ObservationSetRow.MaxFiniteWait + TimeSpan.FromMilliseconds(1),
        TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 2), // a fraction below one millisecond
        Timeout.InfiniteTimeSpan + TimeSpan.FromTicks(-1),    // a negative value other than InfiniteTimeSpan
    };

    [Theory]
    [MemberData(nameof(InvalidWaits))]
    public async Task PutSetAsync_ShouldRejectWithoutClamping_WhenWaitIsInvalid(TimeSpan wait)
    {
        var service = CreateService(statementCount: 10, out var registry, out _);

        var acceptance = await service.PutSetAsync(
            Default(WaitRow(ProjectStableKey, 3, wait)),
            TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidWait, error.Kind);
        Assert.Equal("sets['default'].rows[0]", error.Location);
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task PutSetAsync_ShouldReportUnbound_WhenStatementIdIsOutsideInstrumentationMap()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);
        var reports = CaptureReports(service);

        await service.PutSetAsync(
            Default(
                WaitRow(ProjectStableKey, 99, TimeSpan.FromMilliseconds(100)).OnBuilder(),
                WaitRow(ProjectStableKey, 3, TimeSpan.FromMilliseconds(100)).OnBuilder()),
            TestContext.Current.CancellationToken);

        var report = Assert.Single(reports);
        Assert.Equal(ObservationConfigurationKind.WaitPoint, report.ObservationConfigurationKind);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, Assert.Single(report.EntryResults, result => result.StatementId == 99).Status);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(report.EntryResults, result => result.StatementId == 3).Status);

        // Unbound entries do not go on the wire.
        var message = Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>());
        var entry = Assert.Single(Assert.Single(message.ProjectSnapshots).WaitPoints);
        Assert.Equal(3, entry.StatementId);
    }

    [Fact]
    public async Task PutSetAsync_ShouldConvertFiniteAndInfiniteToWire()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);

        await service.PutSetAsync(
            Default(
                WaitRow(ProjectStableKey, 3, TimeSpan.FromMilliseconds(250)).OnBuilder(),
                WaitRow(ProjectStableKey, 7, Timeout.InfiniteTimeSpan).OnBuilder()),
            TestContext.Current.CancellationToken);

        var message = Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>());
        var snapshot = Assert.Single(message.ProjectSnapshots);
        Assert.Equal(BuildId, snapshot.BuildIdGuid);
        Assert.Collection(
            snapshot.WaitPoints,
            entry =>
            {
                Assert.Equal(3, entry.StatementId);
                Assert.Equal(250, entry.WaitMs);
                Assert.False(entry.Infinite);
            },
            entry =>
            {
                Assert.Equal(7, entry.StatementId);
                Assert.Equal(0, entry.WaitMs);
                Assert.True(entry.Infinite);
            });
    }

    [Fact]
    public async Task PutSetAsync_ShouldSendEmptySnapshot_AsClearAll()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);

        await service.PutSetAsync(Default(), TestContext.Current.CancellationToken);

        // Whole replacement: a connected project without rows is also included, as a snapshot with no entries, to clear the past configuration.
        var message = Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>());
        var snapshot = Assert.Single(message.ProjectSnapshots);
        Assert.Empty(snapshot.WaitPoints);
    }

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
