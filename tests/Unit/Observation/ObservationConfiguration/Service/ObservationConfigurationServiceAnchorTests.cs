using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Observation.Registration;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>The anchor is required: if the request to place a row does not carry one, it is added from a connected build of that Key, and if it cannot be added, the request is rejected with AnchorUnavailable and the ledger does not change.</summary>
public sealed class ObservationConfigurationServiceAnchorTests
{
    private static readonly ProjectInstrumentationMap Map = StatementAnchorTableTests.CheckoutMap;
    private static readonly string ProjectStableKey = Map.ProjectStableKey;

    [Fact]
    public async Task PutRowAsync_ShouldTakeTheAnchorFromTheConnectedBuild_WhenTheRequestOmitsIt()
    {
        var repository = new ProcessRepository();
        var project = Connect(repository, withSource: true);
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry);

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 1) with { Anchor = null }, TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        var row = Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows);
        Assert.Equal(new StatementAnchor("Services/Checkout.cs", "Shop.Checkout.Handle()", "var total = Sum(order);", 0), row.Anchor);
        Assert.Equal(project.StatementAnchors.AnchorOf(1), row.Anchor);
        var report = Assert.Single(acceptance.BindingReports);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(report.EntryResults).Status);
    }

    [Fact]
    public async Task PutRowAsync_ShouldKeepTheAnchorOfTheRequest()
    {
        var repository = new ProcessRepository();
        Connect(repository, withSource: true);
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry);
        var carried = new StatementAnchor("Services/Checkout.cs", "Shop.Checkout.Handle()", "Log();", 0);

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 1) with { Anchor = carried }, TestContext.Current.CancellationToken);

        // A carried anchor is not overwritten. If it does not match the statement of the build, the row is Unbound (never attached to a different statement silently).
        Assert.True(acceptance.IsAccepted);
        Assert.Equal(carried, Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).Anchor);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, Assert.Single(Assert.Single(acceptance.BindingReports).EntryResults).Status);
    }

    public static TheoryData<string, int, bool, string> UnavailableCases => new()
    {
        // (builds to connect, statement, whether the source was delivered, part of the reason)
        { "none", 1, true, "no build of project 'src/App' is connected" },
        { "one", 1, false, "the source of the build was not delivered" },
        { "one", 40, true, "StatementId 40 is not in a connected build" },
    };

    [Theory]
    [MemberData(nameof(UnavailableCases))]
    public async Task PutRowAsync_ShouldRejectWithAnchorUnavailable_AndKeepTheLedger_WhenTheAnchorCannotBeTaken(string builds, int statementId, bool withSource, string reason)
    {
        var repository = new ProcessRepository();
        if (builds == "one")
        {
            Connect(repository, withSource);
        }

        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry);
        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, statementId) with { Anchor = null }, TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((ObservationConfigurationValidationErrorKind.AnchorUnavailable, "sets['default'].rows[0]"), (error.Kind, error.Location));
        Assert.Contains(reason, error.Detail);
        Assert.Equal(0, registry.Current.Revision);
        Assert.True(registry.Current.Accepted.IsEmpty);
    }

    [Fact]
    public async Task PutRowAsync_ShouldReject_WhenConnectedBuildsDisagreeOnTheStatement()
    {
        var repository = new ProcessRepository();
        Connect(repository, withSource: true);
        // In another build of the same Key, the statement with the same number has a different text (only one of them was edited).
        var edited = StatementAnchorTableTests.CheckoutSource.Select(line => line.Replace("Sum(order)", "Sum(order, tax)", StringComparison.Ordinal)).ToArray();
        Connect(repository, withSource: true, source: edited);
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry);

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 1) with { Anchor = null }, TestContext.Current.CancellationToken);
        var agreed = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 0) with { Anchor = null }, TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        Assert.Contains("disagree on StatementId 1", Assert.Single(acceptance.ValidationErrors).Detail);
        // A row can be placed on a statement that agrees.
        Assert.True(agreed.IsAccepted);
        Assert.Equal(0, Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).StatementId);
    }

    [Fact]
    public async Task PutSetAsync_ShouldFillOnlyTheMissingAnchors_AndRejectTheWholeSet_WhenOneCannotBeFilled()
    {
        var repository = new ProcessRepository();
        Connect(repository, withSource: true);
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry);

        var rejected = await service.PutSetAsync(
            Set("order-flow", Row(ProjectStableKey, 0) with { Anchor = null }, Row("not/Connected", 1) with { Anchor = null }),
            TestContext.Current.CancellationToken);
        var accepted = await service.PutSetAsync(
            Set("order-flow", Row(ProjectStableKey, 0) with { Anchor = null }, Row("not/Connected", 1)),
            TestContext.Current.CancellationToken);

        Assert.False(rejected.IsAccepted);
        Assert.Equal("sets['order-flow'].rows[1]", Assert.Single(rejected.ValidationErrors).Location);
        Assert.True(accepted.IsAccepted);
        var rows = registry.Current.Accepted.Sets["order-flow"].Rows;
        Assert.Equal("Log();", rows[0].Anchor!.Text);
        Assert.Equal(AnyAnchor, rows[1].Anchor);
    }

    [Fact]
    public async Task ReplaceAllAsync_ShouldNotFillAnchors_AndRejectRowsWithoutOne()
    {
        // Rows in a file have their anchors (loading does not add them).
        var repository = new ProcessRepository();
        Connect(repository, withSource: true);
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry);

        var acceptance = await service.ReplaceAllAsync(_ => ObservationConfigurationTestData.Accepted(Set("order-flow", Row(ProjectStableKey, 0) with { Anchor = null })), TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        Assert.Equal(ObservationConfigurationValidationErrorKind.AnchorUnavailable, Assert.Single(acceptance.ValidationErrors).Kind);
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task PutRowAsync_ShouldReject_AnAnchorWithEmptyFields()
    {
        var service = ObservationServiceFactory.CreateObservationConfigurationService(new ProcessRepository(), out _);

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 0) with { Anchor = AnyAnchor with { Text = " " } }, TestContext.Current.CancellationToken);

        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((ObservationConfigurationValidationErrorKind.InvalidAnchor, "sets['default'].rows[0].anchor"), (error.Kind, error.Location));
    }

    private static ObservedProject Connect(ProcessRepository repository, bool withSource, IReadOnlyList<string>? source = null)
    {
        var process = new ObservedProcessBuilder().WithProject(Map).RegisterTo(repository);
        var project = process.Projects.Values.Single();
        var lines = source ?? StatementAnchorTableTests.CheckoutSource;
        project.StatementAnchors = withSource
            ? StatementAnchorTable.Build(Map, fileId => fileId == 0 ? lines : null)
            : StatementAnchorTable.WithoutSource(Map);
        return project;
    }
}
