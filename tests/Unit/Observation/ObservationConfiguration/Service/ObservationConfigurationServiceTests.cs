using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration.Service;

/// <summary>
/// The lifecycle contract of the configuration entrance (ObservationConfigurationService): whole replacement of an Observation Set and row / set operations, the acceptance result, the single Revision,
/// the survival of the ledger, dedup / prune of bindings, and the reader. <see cref="ObservationConfigurationBindingJudgeTests"/> owns the binding rules, and <see cref="ObservationConfigurationServiceAnchorTests"/> owns adding anchors.
/// </summary>
public sealed class ObservationConfigurationServiceTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task PutSetAsync_ShouldKeepEmptySet_AndAdvanceRevision()
    {
        var service = CreateService(out var registry);

        var acceptance = await service.PutSetAsync(Default(), TestContext.Current.CancellationToken);

        // Distinguishes "never set (Revision 0)" from "there is an empty set (the Revision advances)". An empty set is not removed either (only RemoveSet removes a set).
        Assert.True(acceptance.IsAccepted);
        Assert.Equal(1, acceptance.Revision);
        Assert.Equal(1, registry.Current.Revision);
        Assert.Empty(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows);
    }

    [Fact]
    public async Task PutSetAsync_ShouldStoreAccepted_WhenNoProcessIsConnected()
    {
        var service = CreateService(new ProcessRepository(), out var registry);

        var acceptance = await service.PutSetAsync(Default(Row(ProjectStableKey, 3)), TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        // There is no run, so the bindings are empty (whether Bound or Unbound is unknown).
        Assert.Empty(acceptance.BindingReports);
        Assert.Equal(3, Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).StatementId);
    }

    [Fact]
    public async Task PutSetAsync_ShouldReject_WhenProjectStableKeyIsInvalid()
    {
        // ProjectStableKeyContractTests owns the full matrix of lexical forms. This test covers only "reject and do not change the ledger".
        var service = CreateService(out var registry);

        var acceptance = await service.PutSetAsync(Default(Row("/tests/debuggees/TestProject", 3)), TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidProjectStableKey, error.Kind);
        Assert.Equal("sets['default'].rows[0]", error.Location);
        Assert.Equal(0, acceptance.Revision);
        Assert.Equal(0, registry.Current.Revision);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Upper-Case")]
    [InlineData("has space")]
    [InlineData("dot.dot")]
    public async Task PutSetAsync_ShouldReject_WhenSetIdIsNotKebabCase(string setId)
    {
        var service = CreateService(out var registry);

        var acceptance = await service.PutSetAsync(Set(setId), TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        Assert.Contains(acceptance.ValidationErrors, error => error.Kind == ObservationConfigurationValidationErrorKind.InvalidEntryId);
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task PutSetAsync_ShouldReject_WhenNameIsEmpty()
    {
        var service = CreateService(out var registry);

        var acceptance = await service.PutSetAsync(Set("order-flow") with { Name = " " }, TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((ObservationConfigurationValidationErrorKind.MissingName, "sets['order-flow']"), (error.Kind, error.Location));
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task PutRowAsync_ShouldCompareProjectStableKeysOrdinally()
    {
        var service = CreateService(out var registry);

        await service.PutRowAsync(ObservationSet.DefaultId, Row("tests/App", 3), TestContext.Current.CancellationToken);
        await service.PutRowAsync(ObservationSet.DefaultId, Row("tests/app", 3), TestContext.Current.CancellationToken);

        // Keys that differ only in case are rows of different projects.
        Assert.Equal(2, registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows.Count);
    }

    [Fact]
    public async Task ApplyObservationConfigurationAsync_ShouldBeNoOp_WhenObservationConfigurationWasNeverSet_OrRunIsNotRegistered()
    {
        var service = CreateService(out _, out var sentMessages);

        await service.ApplyObservationConfigurationAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.Empty(sentMessages);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 3)), TestContext.Current.CancellationToken);
        var sentByReplace = sentMessages.Count;
        await service.ApplyObservationConfigurationAsync(runId: Guid.NewGuid(), TestContext.Current.CancellationToken);
        Assert.Equal(sentByReplace, sentMessages.Count);
    }

    [Fact]
    [Trait("Spec", "Spec.ObservationConfiguration.SystemNeverChangesIntent")]
    public async Task ObservationConfiguration_ShouldSurviveProcessUnregistration()
    {
        var repository = new ProcessRepository();
        var process = RegisterProcess(repository, ProcessId);
        var service = CreateService(repository, out var registry);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 3)), TestContext.Current.CancellationToken);
        repository.Unregister(process.WebSocketClientId);

        // The observation configuration ledger outlives the process session (the premise of automatic reapplication after a reconnect).
        Assert.Equal(3, Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).StatementId);
    }

    [Fact]
    public async Task BindingReport_ShouldDeduplicateSameRevision_AndReportNewRevision()
    {
        var repository = new ProcessRepository();
        var process = RegisterProcess(repository, ProcessId);
        var service = CreateService(repository, out _);
        var reports = CaptureReports(service);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 99)), TestContext.Current.CancellationToken);
        await service.ApplyObservationConfigurationAsync(process.RunId, TestContext.Current.CancellationToken);
        Assert.Single(reports);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 99)), TestContext.Current.CancellationToken);

        Assert.Collection(
            reports,
            first => Assert.Equal(1, first.Revision),
            second => Assert.Equal(2, second.Revision));
    }

    [Fact]
    public async Task PruneDisconnected_ShouldAllowReportAgain_AfterReconnectWithSameBuild()
    {
        var repository = new ProcessRepository();
        var process = RegisterProcess(repository, ProcessId);
        var service = CreateService(repository, out _);
        var reports = CaptureReports(service);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 3)), TestContext.Current.CancellationToken);
        Assert.Single(reports);

        repository.Unregister(process.WebSocketClientId);
        service.PruneDisconnected();

        // When the same (project, build) reconnects after a disconnect, the binding is reported again even for the same revision
        // (if the memo remained, the report would not reach subscribers after the reconnect).
        var reconnected = RegisterProcess(repository, ProcessId);
        await service.ApplyObservationConfigurationAsync(reconnected.RunId, TestContext.Current.CancellationToken);

        Assert.Equal(2, reports.Count);
        Assert.All(reports, report => Assert.Equal(1, report.Revision));
    }

    [Fact]
    public async Task PruneDisconnected_ShouldKeepEntries_ReferencedByConnectedProcesses()
    {
        var repository = new ProcessRepository();
        var process = RegisterProcess(repository, ProcessId);
        var otherProcess = RegisterProcess(repository, ProcessId + 1);
        var service = CreateService(repository, out _);
        var reports = CaptureReports(service);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 3)), TestContext.Current.CancellationToken);
        Assert.Single(reports);

        repository.Unregister(process.WebSocketClientId);
        service.PruneDisconnected();
        await service.ApplyObservationConfigurationAsync(otherProcess.RunId, TestContext.Current.CancellationToken);

        // The memo of a (project, build) that a connected process refers to remains, so it is not reported again.
        Assert.Single(reports);
    }

    [Fact]
    public async Task Revision_ShouldBeSingleAndMonotonic_AcrossKinds()
    {
        var service = CreateService(out var registry);
        var reports = CaptureReports(service);

        var first = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3).OnBuilder(), TestContext.Current.CancellationToken);
        var second = await service.PutRowAsync(ObservationSet.DefaultId, WaitRow(ProjectStableKey, 4, Timeout.InfiniteTimeSpan).OnBuilder(), TestContext.Current.CancellationToken);
        var third = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3, "payload").OnBuilder(), TestContext.Current.CancellationToken);

        Assert.Equal([1L, 2L, 3L], [first.Revision, second.Revision, third.Revision]);
        Assert.Equal(3, registry.Current.Revision);
        // A single Revision across kinds. Each time the version advances, every kind that has results is judged and reported again with the new version (only re-judging the same version is suppressed).
        Assert.Equal([1L, 2L, 3L], reports.Where(report => report.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint).Select(report => report.Revision));
        Assert.Equal([2L, 3L], reports.Where(report => report.ObservationConfigurationKind == ObservationConfigurationKind.WaitPoint).Select(report => report.Revision));
        Assert.Equal([3L], reports.Where(report => report.ObservationConfigurationKind == ObservationConfigurationKind.WatchExpression).Select(report => report.Revision));
    }

    [Fact]
    public async Task Acceptance_ShouldIncludeBindingForAllConnectedBuilds()
    {
        var repository = new ProcessRepository();
        var otherBuildId = Guid.NewGuid();
        new ObservedProcessBuilder().WithProcessId(ProcessId).WithProject(BuildId, statementCount: 10).RegisterTo(repository);
        new ObservedProcessBuilder().WithProcessId(ProcessId + 1).WithProject(otherBuildId, statementCount: 2).RegisterTo(repository);
        var service = CreateService(repository, out _);

        var acceptance = await service.PutSetAsync(Default(Row(ProjectStableKey, 5).OnBuilder()), TestContext.Current.CancellationToken);

        // The binding results for all connected builds are returned synchronously. Statement 5 is Bound in the build with 10 statements and Unbound in the build with 2 statements.
        Assert.True(acceptance.IsAccepted);
        var byBuild = acceptance.BindingReports.Where(report => report.ObservationConfigurationKind == ObservationConfigurationKind.Tracepoint).ToDictionary(report => report.BuildId);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Bound, Assert.Single(byBuild[BuildId].EntryResults).Status);
        Assert.Equal(ObservationConfigurationEntryBindingStatus.Unbound, Assert.Single(byBuild[otherBuildId].EntryResults).Status);
    }

    [Fact]
    public async Task Acceptance_ShouldReject_AndKeepPreviousAccepted_WhenValidationFails()
    {
        var service = CreateService(out var registry);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), TestContext.Current.CancellationToken);

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, -1), TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal(ObservationConfigurationValidationErrorKind.InvalidStatementId, error.Kind);
        Assert.Equal("sets['default'].rows[1]", error.Location);
        Assert.Equal(1, acceptance.Revision);
        Assert.Equal(3, Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).StatementId);
    }

    [Fact]
    public async Task GetView_ShouldExposeSnapshot_LatestBindings_AndAppliedReport()
    {
        var repository = new ProcessRepository();
        var process = RegisterProcess(repository, ProcessId);
        var service = CreateService(repository, out _);

        await service.PutSetAsync(Default(Row(ProjectStableKey, 3, "payload").OnBuilder()), TestContext.Current.CancellationToken);
        var feedbackMessage = new ObservationConfigurationAppliedMessage { BuildIdGuid = BuildId, Revision = 1, AppliedTickSeq = 42 };
        feedbackMessage.WatchExpressionResults.Add(new TraceValueExpressionCompilationResult
        {
            StatementId = 3,
            Expression = "payload",
            Status = TraceValueExpressionCompilationStatus.Accepted,
        });
        var feedback = service.ResolveAppliedReport(feedbackMessage, process.WebSocketClientId);

        var view = service.GetView(ObservationConfigurationPersistenceState.Disabled);

        Assert.NotNull(feedback);
        Assert.Equal(1, view.Snapshot.Revision);
        Assert.Equal(3, Assert.Single(view.Snapshot.Accepted.Sets[ObservationSet.DefaultId].Rows).StatementId);
        Assert.Equal([ObservationConfigurationKind.Tracepoint, ObservationConfigurationKind.WatchExpression], view.BindingReports.Select(report => report.ObservationConfigurationKind));
        var latestFeedback = Assert.Single(view.AppliedReports);
        Assert.Equal(
            (process.RunId, BuildId, ProjectStableKey, 1L, 42UL),
            (latestFeedback.RunId, latestFeedback.BuildId, latestFeedback.ProjectStableKey, latestFeedback.Revision, latestFeedback.AppliedTickSeq));
        Assert.Equal("payload", Assert.Single(latestFeedback.WatchExpressionResults).Expression);

        // Feedback from an unregistered connection or an unknown project is discarded.
        Assert.Null(service.ResolveAppliedReport(feedbackMessage, Guid.NewGuid()));
        Assert.Null(service.ResolveAppliedReport(new ObservationConfigurationAppliedMessage { BuildIdGuid = Guid.NewGuid() }, process.WebSocketClientId));
    }

    [Fact]
    public async Task GetView_ShouldDropBindingReport_WhenKindBecomesEmpty()
    {
        var repository = new ProcessRepository();
        RegisterProcess(repository, ProcessId);
        var service = CreateService(repository, out _);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3, "payload").OnBuilder(), TestContext.Current.CancellationToken);
        Assert.Equal([ObservationConfigurationKind.Tracepoint, ObservationConfigurationKind.WatchExpression], service.GetView(ObservationConfigurationPersistenceState.Disabled).BindingReports.Select(report => report.ObservationConfigurationKind));
        var reports = CaptureReports(service);

        // Removing the row also removes its expressions, and the results of both kinds disappear from the reader (the Bound of the previous version does not remain).
        // An empty report is issued exactly once, in both the acceptance result and the event, so that subscribers can clear the results of the previous version.
        var acceptance = await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, TestContext.Current.CancellationToken);

        Assert.True(acceptance.IsAccepted);
        Assert.Equal([ObservationConfigurationKind.Tracepoint, ObservationConfigurationKind.WatchExpression], acceptance.BindingReports.Select(report => report.ObservationConfigurationKind));
        Assert.All(acceptance.BindingReports, report => Assert.Empty(report.EntryResults));
        Assert.Equal(acceptance.BindingReports, reports);
        Assert.Empty(service.GetView(ObservationConfigurationPersistenceState.Disabled).BindingReports);

        // Removing it once more (it is already gone) issues no empty report.
        var again = await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, TestContext.Current.CancellationToken);
        Assert.False(again.IsAccepted);
        Assert.Empty(again.BindingReports);
    }

    [Fact]
    public async Task PruneDisconnected_ShouldDropFeedback_OfTerminatedRun()
    {
        var repository = new ProcessRepository();
        var process = RegisterProcess(repository, ProcessId);
        var service = CreateService(repository, out _);
        service.ResolveAppliedReport(new ObservationConfigurationAppliedMessage { BuildIdGuid = BuildId, Revision = 0 }, process.WebSocketClientId);
        Assert.Single(service.GetView(ObservationConfigurationPersistenceState.Disabled).AppliedReports);

        repository.Unregister(process.WebSocketClientId);
        service.PruneDisconnected();

        Assert.Empty(service.GetView(ObservationConfigurationPersistenceState.Disabled).AppliedReports);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task RowOperations_ShouldSerializeUnderGate_AndReadTheLatestSet()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new BlockingFirstObservationConfigurationMessageSender();
        var repository = new ProcessRepository();
        RegisterProcess(repository, ProcessId);
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry, sender);

        var putA = service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), ct);
        await sender.FirstSendEntered.WaitAsync(ct);

        // While A is delivering (inside the gate), B waits at the gate, and changes its one place after reading the result of A.
        var putB = service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 4), ct);
        Assert.False(putB.IsCompleted);
        Assert.Equal(1, registry.Current.Revision);

        sender.ReleaseFirstSend();
        await Task.WhenAll(putA, putB);

        Assert.Equal(2, registry.Current.Revision);
        Assert.Equal([3, 4], registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows.Select(row => row.StatementId));
    }

    private static List<ObservationConfigurationBindingReport> CaptureReports(ObservationConfigurationService service)
    {
        var reports = new List<ObservationConfigurationBindingReport>();
        service.BindingReported += reports.Add;
        return reports;
    }

    private static ObservedProcess RegisterProcess(ProcessRepository repository, int processId)
        => new ObservedProcessBuilder()
            .WithProcessId(processId)
            .WithProject(BuildId, statementCount: 10)
            .RegisterTo(repository);

    private static ObservationConfigurationService CreateService(out ObservationConfigurationRegistry registry)
        => CreateService(out registry, out _);

    private static ObservationConfigurationService CreateService(out ObservationConfigurationRegistry registry, out List<IProtocolMessage> sentMessages)
    {
        var repository = new ProcessRepository();
        RegisterProcess(repository, ProcessId);
        var messages = new List<IProtocolMessage>();
        sentMessages = messages;
        return ObservationServiceFactory.CreateObservationConfigurationService(repository, out registry, new CapturingObservationConfigurationMessageSender(messages));
    }

    private static ObservationConfigurationService CreateService(ProcessRepository repository, out ObservationConfigurationRegistry registry)
        => ObservationServiceFactory.CreateObservationConfigurationService(repository, out registry);
}
