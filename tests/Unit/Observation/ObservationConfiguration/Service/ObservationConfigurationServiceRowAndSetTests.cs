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
/// Row and set operations of the configuration entrance (ObservationConfigurationService): replacing and appending rows, `default`, which always exists, and EntryNotFound for other missing sets,
/// removing and read-modify-write of a row (UpdateRow), creating and renaming sets, switching the current set and removing sets. <see cref="ObservationConfigurationServiceTests"/> owns the overall lifecycle.
/// </summary>
public sealed class ObservationConfigurationServiceRowAndSetTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task PutRowAsync_ShouldReplaceTheRowOfTheSameStatement_InPlace_AndAppendNewRows()
    {
        var service = CreateService(out var registry);

        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), TestContext.Current.CancellationToken);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 4), TestContext.Current.CancellationToken);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3, "payload"), TestContext.Current.CancellationToken);

        Assert.Collection(
            registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows,
            row =>
            {
                Assert.Equal(3, row.StatementId);
                Assert.Equal(["payload"], row.Expressions);
            },
            row => Assert.Equal(4, row.StatementId));
    }

    [Fact]
    public async Task RowOperations_ShouldCreateTheDefaultSet_WhenItIsMissing()
    {
        var service = CreateService(out var registry);

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), TestContext.Current.CancellationToken);

        // `default` is a set of the same form as the others but always exists, so a row can be placed without creating it (its name is the id; it is the current set).
        Assert.True(acceptance.IsAccepted);
        var set = registry.Current.Accepted.Sets[ObservationSet.DefaultId];
        Assert.Equal((ObservationSet.DefaultId, ObservationSet.DefaultId), (set.Id, set.Name));
        Assert.Equal(ObservationSet.DefaultId, registry.Current.Accepted.CurrentSetId);
        Assert.Single(set.Rows);
    }

    [Fact]
    public async Task Operations_ShouldReportEntryNotFound_WhenANonDefaultSetIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);

        // Sets other than `default` are not created automatically (only `PutSetAsync` and `CreateSetAsync` create them).
        var putRow = await service.PutRowAsync("ai-probe", Row(ProjectStableKey, 3), ct);
        var update = await service.UpdateRowAsync("ai-probe", ProjectStableKey, 3, _ => Row(ProjectStableKey, 3), ct);
        var current = await service.SetCurrentSetAsync("ai-probe", ct);
        var removeSet = await service.RemoveSetAsync("ai-probe", ct);

        foreach (var acceptance in new[] { putRow, update, current, removeSet })
        {
            Assert.False(acceptance.IsAccepted);
            var error = Assert.Single(acceptance.ValidationErrors);
            Assert.Equal((ObservationConfigurationValidationErrorKind.EntryNotFound, "sets['ai-probe']"), (error.Kind, error.Location));
        }

        Assert.Equal(0, registry.Current.Revision);
        Assert.True(registry.Current.Accepted.IsEmpty);
    }

    [Fact]
    public async Task RemoveRowAsync_ShouldRemoveTheRow_AndRejectAMissingRow()
    {
        var service = CreateService(out var registry);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3, "payload"), TestContext.Current.CancellationToken);
        await service.PutRowAsync(ObservationSet.DefaultId, WaitRow(ProjectStableKey, 4, Timeout.InfiniteTimeSpan), TestContext.Current.CancellationToken);

        var removed = await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, TestContext.Current.CancellationToken);
        var unknown = await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, TestContext.Current.CancellationToken);

        Assert.True(removed.IsAccepted);
        Assert.Equal(4, Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).StatementId);

        Assert.False(unknown.IsAccepted);
        var error = Assert.Single(unknown.ValidationErrors);
        Assert.Equal(ObservationConfigurationValidationErrorKind.EntryNotFound, error.Kind);
        Assert.Equal($"sets['default'].rows['{ProjectStableKey}', 3]", error.Location);
        Assert.Equal(removed.Revision, unknown.Revision);
    }

    [Fact]
    public async Task RemoveRowAsync_ShouldKeepTheSet_WhenTheLastRowIsRemoved()
    {
        var service = CreateService(out var registry);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), TestContext.Current.CancellationToken);

        await service.RemoveRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, TestContext.Current.CancellationToken);

        // A set that became empty also stays (only RemoveSet removes a set).
        Assert.Empty(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows);
    }

    /// <summary>A row with no trace, no wait and no note cannot be placed (a row that does nothing must not stay in the ledger). RemoveRow is what removes a row.</summary>
    [Fact]
    public async Task PutRowAsync_ShouldRejectAnEmptyRow()
    {
        var service = CreateService(out var registry);
        var empty = Row(ProjectStableKey, 3) with { Trace = null };

        var acceptance = await service.PutRowAsync(ObservationSet.DefaultId, empty, TestContext.Current.CancellationToken);

        Assert.False(acceptance.IsAccepted);
        var error = Assert.Single(acceptance.ValidationErrors);
        Assert.Equal((ObservationConfigurationValidationErrorKind.EmptyRow, "sets['default'].rows[0]"), (error.Kind, error.Location));
        Assert.Equal(0, registry.Current.Revision);
    }

    [Fact]
    public async Task UpdateRowAsync_ShouldReadTheCurrentRow_AndWriteTheNextRow()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);
        var seen = new List<ObservationSetRow?>();

        await service.UpdateRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, current =>
        {
            seen.Add(current);
            return Row(ProjectStableKey, 3);
        }, ct);
        await service.UpdateRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, current =>
        {
            seen.Add(current);
            return current! with { Trace = TraceIntent.Of("payload") with { Enabled = false } };
        }, ct);

        Assert.Null(seen[0]);
        Assert.NotNull(seen[1]);
        var row = Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows);
        Assert.Equal((false, "payload"), (row.Trace!.Enabled, Assert.Single(row.Expressions)));
    }

    [Fact]
    public async Task UpdateRowAsync_ShouldRemoveTheRow_WhenTheUpdateReturnsNull()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), ct);

        var removed = await service.UpdateRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, _ => null, ct);
        // Removing a row that does not exist does nothing (it is not rejected).
        var absent = await service.UpdateRowAsync(ObservationSet.DefaultId, ProjectStableKey, 5, _ => null, ct);

        Assert.True(removed.IsAccepted);
        Assert.True(absent.IsAccepted);
        Assert.Empty(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows);
    }

    [Fact]
    public async Task UpdateRowAsync_ShouldThrow_WhenTheUpdatedRowPointsElsewhere()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateRowAsync(ObservationSet.DefaultId, ProjectStableKey, 3, _ => Row(ProjectStableKey, 4), ct));

        // The gate is released, and the ledger does not change.
        Assert.Equal(0, registry.Current.Revision);
        Assert.True((await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 3), ct)).IsAccepted);
    }

    /// <summary>Rows of a set that is not the current set can be placed but are not sent. After switching, only the rows of the new set are sent (the on / off of each row is kept).</summary>
    [Fact]
    public async Task SetCurrentSetAsync_ShouldSendOnlyTheRowsOfTheNewCurrentSet_AndKeepTheTraceSwitches()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry, out var sentMessages);
        await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3).OnBuilder(), Row(ProjectStableKey, 4).OnBuilder() with { Trace = new TraceIntent(Enabled: false, []) }), ct);
        await service.PutSetAsync(Set("ai-probe", Row(ProjectStableKey, 5).OnBuilder()), ct);
        Assert.Equal(0, LastEnabledBits(sentMessages));

        var switched = await service.SetCurrentSetAsync("order-flow", ct);

        Assert.True(switched.IsAccepted);
        Assert.Equal("order-flow", registry.Current.Accepted.CurrentSetId);
        Assert.Equal([true, false], registry.Current.Accepted.Sets["order-flow"].Rows.Select(row => row.IsTracing));
        Assert.Equal(0b1000, LastEnabledBits(sentMessages));

        await service.SetCurrentSetAsync("ai-probe", ct);
        Assert.Equal(0b10_0000, LastEnabledBits(sentMessages));
    }

    /// <summary>Switching sends the same thing as placing all the rows of the current set again. Waits that the new set does not have are released.</summary>
    [Fact]
    public async Task SetCurrentSetAsync_ShouldReleaseTheWaitsThatOnlyThePreviousSetHad()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out _, out var sentMessages);
        await service.PutSetAsync(Set("order-flow", WaitRow(ProjectStableKey, 3, Timeout.InfiniteTimeSpan).OnBuilder()), ct);
        await service.PutSetAsync(Set("ai-probe", Row(ProjectStableKey, 4).OnBuilder()), ct);
        await service.SetCurrentSetAsync("order-flow", ct);
        Assert.Single(Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>().Last().ProjectSnapshots).WaitPoints);

        await service.SetCurrentSetAsync("ai-probe", ct);

        Assert.Empty(Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>().Last().ProjectSnapshots).WaitPoints);
    }

    [Fact]
    public async Task SetCurrentSetAsync_ShouldReportEntryNotFound_AndKeepTheCurrentSet_WhenTheSetIsMissing()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);
        await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3).OnBuilder()), ct);
        await service.SetCurrentSetAsync("order-flow", ct);
        var revision = registry.Current.Revision;

        var missing = await service.SetCurrentSetAsync("ai-probe", ct);

        Assert.False(missing.IsAccepted);
        Assert.Equal((ObservationConfigurationValidationErrorKind.EntryNotFound, "sets['ai-probe']"), (Assert.Single(missing.ValidationErrors).Kind, missing.ValidationErrors[0].Location));
        Assert.Equal(revision, registry.Current.Revision);
        Assert.Equal("order-flow", registry.Current.Accepted.CurrentSetId);
    }

    [Fact]
    public async Task RemoveSetAsync_ShouldRemoveTheSetWithItsRows_AndRejectAMissingSet()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry, out var sentMessages);
        await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3).OnBuilder()), ct);
        await service.PutSetAsync(Set("ai-probe", Row(ProjectStableKey, 4).OnBuilder()), ct);
        await service.SetCurrentSetAsync("ai-probe", ct);

        var removed = await service.RemoveSetAsync("order-flow", ct);
        var again = await service.RemoveSetAsync("order-flow", ct);

        Assert.True(removed.IsAccepted);
        Assert.Equal(["ai-probe", ObservationSet.DefaultId], registry.Current.Accepted.Sets.Keys);
        // Removing a set that is not the current set does not change the current set.
        Assert.Equal("ai-probe", registry.Current.Accepted.CurrentSetId);
        Assert.Equal(0b1_0000, LastEnabledBits(sentMessages));
        Assert.False(again.IsAccepted);
        Assert.Equal(ObservationConfigurationValidationErrorKind.EntryNotFound, Assert.Single(again.ValidationErrors).Kind);
    }

    [Fact]
    public async Task RemoveSetAsync_ShouldMakeTheDefaultSetCurrent_WhenTheCurrentSetIsRemoved()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry, out var sentMessages);
        await service.PutRowAsync(ObservationSet.DefaultId, Row(ProjectStableKey, 2).OnBuilder(), ct);
        await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3).OnBuilder()), ct);
        await service.SetCurrentSetAsync("order-flow", ct);
        Assert.Equal(0b1000, LastEnabledBits(sentMessages));

        var removed = await service.RemoveSetAsync("order-flow", ct);

        Assert.True(removed.IsAccepted);
        Assert.Equal(ObservationSet.DefaultId, registry.Current.Accepted.CurrentSetId);
        Assert.Equal(0b100, LastEnabledBits(sentMessages));
    }

    [Fact]
    public async Task CreateSetAsync_ShouldCreateAnEmptySet_WithAnIdFromTheName_WithoutMakingItCurrent()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);

        var created = await service.CreateSetAsync("  Order flow ", ct);
        var again = await service.CreateSetAsync("Order flow", ct);

        Assert.True(created.IsAccepted);
        Assert.True(again.IsAccepted);
        var sets = registry.Current.Accepted.Sets;
        Assert.Equal(
            [("order-flow", "Order flow", 0), ("order-flow-2", "Order flow", 0)],
            sets.Values.Where(set => set.Id != ObservationSet.DefaultId).Select(set => (set.Id, set.Name, set.Rows.Count)));
        Assert.Equal(ObservationSet.DefaultId, registry.Current.Accepted.CurrentSetId);
    }

    /// <summary>If the name is empty, the id is a sequential number and the name is the same as the id (a set with an empty name is never created).</summary>
    [Fact]
    public async Task CreateSetAsync_ShouldNameTheSetAfterItsId_WhenTheNameIsEmpty()
    {
        var service = CreateService(out var registry);

        await service.CreateSetAsync(" ", TestContext.Current.CancellationToken);

        var set = Assert.Single(registry.Current.Accepted.Sets.Values, set => set.Id != ObservationSet.DefaultId);
        Assert.Equal(("set-1", "set-1"), (set.Id, set.Name));
    }

    /// <summary>Only the name changes (the id, the rows and the current set do not). Leading and trailing spaces of the name are dropped.</summary>
    [Fact]
    public async Task RenameSetAsync_ShouldChangeOnlyTheName()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);
        await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3).OnBuilder()), ct);

        var renamed = await service.RenameSetAsync("order-flow", " Checkout ", ct);

        Assert.True(renamed.IsAccepted);
        var set = registry.Current.Accepted.Sets["order-flow"];
        Assert.Equal(("order-flow", "Checkout", ObservationSet.DefaultId), (set.Id, set.Name, registry.Current.Accepted.CurrentSetId));
        Assert.Equal(3, Assert.Single(set.Rows).StatementId);
    }

    [Fact]
    public async Task RenameSetAsync_ShouldRejectAMissingSet_AndAnEmptyName()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);
        await service.PutSetAsync(Set("order-flow"), ct);
        var revision = registry.Current.Revision;

        var missing = await service.RenameSetAsync("ai-probe", "Probe", ct);
        var empty = await service.RenameSetAsync("order-flow", "  ", ct);

        Assert.Equal((ObservationConfigurationValidationErrorKind.EntryNotFound, "sets['ai-probe']"), (Assert.Single(missing.ValidationErrors).Kind, missing.ValidationErrors[0].Location));
        Assert.Equal(ObservationConfigurationValidationErrorKind.MissingName, Assert.Single(empty.ValidationErrors).Kind);
        Assert.Equal(revision, registry.Current.Revision);
        Assert.Equal("order-flow", registry.Current.Accepted.Sets["order-flow"].Name);
    }

    /// <summary>Only the note changes (leading and trailing spaces are dropped). If empty, the note is removed. A missing set is EntryNotFound.</summary>
    [Fact]
    public async Task SetSetNoteAsync_ShouldChangeOnlyTheNote_AndEmptyRemovesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService(out var registry);
        await service.PutSetAsync(Set("order-flow", Row(ProjectStableKey, 3).OnBuilder()) with { Name = "Checkout" }, ct);

        var written = await service.SetSetNoteAsync("order-flow", " Follow one order ", ct);
        Assert.True(written.IsAccepted);
        var set = registry.Current.Accepted.Sets["order-flow"];
        Assert.Equal(("Checkout", "Follow one order"), (set.Name, set.Note));
        Assert.Single(set.Rows);

        await service.SetSetNoteAsync("order-flow", "  ", ct);
        Assert.Null(registry.Current.Accepted.Sets["order-flow"].Note);

        var missing = await service.SetSetNoteAsync("ai-probe", "x", ct);
        Assert.Equal(ObservationConfigurationValidationErrorKind.EntryNotFound, Assert.Single(missing.ValidationErrors).Kind);
    }

    private static int LastEnabledBits(List<IProtocolMessage> sentMessages)
        => Assert.Single(Assert.Single(sentMessages.OfType<ObservationConfigurationMessage>().Last().ProjectSnapshots).EnabledTracepointBits);

    private static ObservationConfigurationService CreateService(out ObservationConfigurationRegistry registry)
        => CreateService(out registry, out _);

    private static ObservationConfigurationService CreateService(out ObservationConfigurationRegistry registry, out List<IProtocolMessage> sentMessages)
    {
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithProject(BuildId, statementCount: 10)
            .RegisterTo(repository);
        var messages = new List<IProtocolMessage>();
        sentMessages = messages;
        return ObservationServiceFactory.CreateObservationConfigurationService(repository, out registry, new CapturingObservationConfigurationMessageSender(messages));
    }
}
