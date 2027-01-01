using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>Verifies the expressions of a row (Watch Expression) (the contract of an expression, the binding through the statement of the row, the form on the wire).</summary>
/// <remarks><see cref="ObservationConfigurationMessageConverterTests"/> owns the conversion to the message, <see cref="ObservationConfigurationBindingJudgeTests"/> owns sending only the rows of the current set and the order of the expressions, and <see cref="ObservationConfigurationServiceTests"/> owns the lifecycle common to all kinds.</remarks>
public sealed class ObservationConfigurationServiceWatchExpressionTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task PutSetAsync_ShouldStoreExpressions_InTheRow()
    {
        var service = CreateService(statementCount: 10, out var registry, out _);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, 3, "payload", "payload.Count") with { Note = "root" }),
            TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        var row = Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows);
        Assert.Equal(["payload", "payload.Count"], row.Expressions);
        Assert.Equal("root", row.Note);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task PutSetAsync_ShouldReject_WhenExpressionIsEmpty(string expression)
    {
        var service = CreateService(statementCount: 10, out _, out _);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, 3, expression)),
            TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((ObservationConfigurationValidationErrorKind.MissingExpression, "sets['default'].rows[0].trace.expressions[0]"), (error.Kind, error.Location));
    }

    [Fact]
    public async Task PutSetAsync_ShouldReject_WhenARowHasTheSameExpressionTwice()
    {
        // An expression is referred to by its string itself, so duplicates within one row cannot be told apart.
        var service = CreateService(statementCount: 10, out var registry, out _);

        var acceptance = await service.PutSetAsync(
            Default(Row(ProjectStableKey, 3, "payload.Count", "payload.Count")),
            TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((ObservationConfigurationValidationErrorKind.DuplicateExpression, "sets['default'].rows[0].trace.expressions[1]", "payload.Count"), (error.Kind, error.Location, error.Detail));
        Assert.Equal(0, registry.Current.Revision);
    }

    /// <summary>The ranges of the extent and the steps are the same as for an Inspect request. An out-of-range number is not clamped; it is rejected with the location of its field.</summary>
    [Theory]
    [InlineData(4, null, null, null, ObservationConfigurationValidationErrorKind.InvalidExtent, "extent.depth", "4 (must be between 0 and 3)")]
    [InlineData(-1, null, null, null, ObservationConfigurationValidationErrorKind.InvalidExtent, "extent.depth", "-1 (must be between 0 and 3)")]
    [InlineData(null, 1001, null, null, ObservationConfigurationValidationErrorKind.InvalidExtent, "extent.elements", "1001 (must be between 0 and 1000)")]
    [InlineData(null, null, 0, null, ObservationConfigurationValidationErrorKind.InvalidExtent, "extent.chars", "0 (must be between 1 and 65536)")]
    [InlineData(null, null, 65537, null, ObservationConfigurationValidationErrorKind.InvalidExtent, "extent.chars", "65537 (must be between 1 and 65536)")]
    [InlineData(null, null, null, 0, ObservationConfigurationValidationErrorKind.InvalidSteps, "steps", "0 (must be between 1 and 1000000)")]
    [InlineData(null, null, null, 1000001, ObservationConfigurationValidationErrorKind.InvalidSteps, "steps", "1000001 (must be between 1 and 1000000)")]
    public async Task PutSetAsync_ShouldReject_WhenExtentOrStepsIsOutOfRange(int? depth, int? elements, int? chars, int? steps, ObservationConfigurationValidationErrorKind kind, string field, string detail)
    {
        var service = CreateService(statementCount: 10, out var registry, out _);
        var row = Row(ProjectStableKey, 3) with { Trace = new TraceIntent(Enabled: true, [new WatchExpression("payload"), new WatchExpression("payload.Items", depth, elements, chars, steps)]) };

        var acceptance = await service.PutSetAsync(Default(row), TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((kind, "sets['default'].rows[0].trace.expressions[1]." + field, detail), (error.Kind, error.Location, error.Detail));
        Assert.Equal(0, registry.Current.Revision);
    }

    /// <summary>Numbers at the ends of the ranges are accepted, and the extent and the steps go on the wire per expression (an expression with the defaults does not have the fields).</summary>
    [Fact]
    public async Task PutSetAsync_ShouldSendExtentAndSteps_OfEachWatchExpression()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);
        var row = Row(ProjectStableKey, 3).OnBuilder() with { Trace = new TraceIntent(Enabled: true, [new WatchExpression("payload"), new WatchExpression("payload.Items", Depth: 3, Elements: 1000, Chars: 65536, Steps: 1000000)]) };

        var acceptance = await service.PutSetAsync(Default(row), TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        var entries = Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>().Last().ProjectSnapshots).WatchExpressions;
        Assert.Equal([("payload", false, false), ("payload.Items", true, true)], entries.Select(entry => (entry.Expression, entry.Extent != null, entry.HasSteps)));
        Assert.Equal((3, 1000, 65536, 1000000), (entries[1].Extent.Depth, entries[1].Extent.Elements, entries[1].Extent.Chars, entries[1].Steps));
    }

    [Fact]
    public async Task PutSetAsync_ShouldReportUnbound_WhenTheRowIsOutsideInstrumentationMap()
    {
        var service = CreateService(statementCount: 10, out _, out var sentMessages);
        var reports = CaptureReports(service);

        await service.PutSetAsync(
            Default(Row(ProjectStableKey, 10, "payload").OnBuilder(), Row(ProjectStableKey, 3, "payload").OnBuilder()),
            TestContext.Current.CancellationToken);

        var report = Assert.Single(reports, report => report.ObservationConfigurationKind == ObservationConfigurationKind.WatchExpression);
        Assert.Collection(
            report.EntryResults,
            stale =>
            {
                Assert.Equal((10, "payload"), (stale.StatementId, stale.Expression));
                Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, stale.Status);
                Assert.NotNull(stale.Reason);
            },
            live =>
            {
                Assert.Equal((3, "payload"), (live.StatementId, live.Expression));
                Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, live.Status);
            });

        // Unbound entries do not go on the wire.
        var message = Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>());
        var entry = Assert.Single(Assert.Single(message.ProjectSnapshots).WatchExpressions);
        Assert.Equal(3, entry.StatementId);
    }

    [Fact]
    public async Task PutSetAsync_ShouldKeepPreviousAccepted_WhenValidationFails()
    {
        var service = CreateService(statementCount: 10, out var registry, out _);
        await service.PutSetAsync(Default(Row(ProjectStableKey, 3, "payload")), TestContext.Current.CancellationToken);

        var acceptance = await service.PutSetAsync(Default(Row(ProjectStableKey, 3, " ")), TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        Assert.Equal(["payload"], Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).Expressions);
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
