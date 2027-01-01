using static RealtimeDebugger.Tests.Fixtures.Observation.ObservationConfigurationTestData;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationConfiguration;

public sealed class ObservationConfigurationConcurrencyTests
{
    private const int ProcessId = 1234;
    private const string ProjectStableKey = ObservedProcessBuilder.DefaultProjectStableKey;
    private static readonly Guid BuildId = Guid.NewGuid();

    [Fact]
    public async Task ConcurrentReplacements_ShouldEnqueueInRevisionOrder_AndFinishWithLatestSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new BlockingFirstObservationConfigurationMessageSender();
        var repository = CreateRepository();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry, sender);

        var replaceA = service.PutSetAsync(SetWithRow("tp-a", statementId: 3), ct);
        await sender.FirstSendEntered.WaitAsync(ct);

        var replaceB = service.PutSetAsync(SetWithRow("tp-b", statementId: 4), ct);

        Assert.Equal(1, sender.CallCount);
        Assert.False(replaceB.IsCompleted);
        Assert.Equal(1, registry.Current.Revision);

        sender.ReleaseFirstSend();
        await Task.WhenAll(replaceA, replaceB);

        Assert.Equal(2, registry.Current.Revision);
        Assert.Equal("tp-b", NoteOfTheOnlyRow(registry));
        AssertSentInOrder(sender.Sent, firstBits: 0b1000, secondBits: 0b1_0000);
    }

    [Fact]
    public async Task ProjectAutoApplyRacingWithReplacement_ShouldReadLatestInsideGate_AndFinishWithReplacement()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new BlockingFirstObservationConfigurationMessageSender();
        var repository = new ProcessRepository();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(repository, out var registry, sender);

        await service.PutSetAsync(SetWithRow("tp-a", statementId: 3), ct);
        var process = new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithProject(BuildId, statementCount: 10)
            .RegisterTo(repository);

        var autoApplyA = service.ApplyObservationConfigurationAsync(process.RunId, ct);
        await sender.FirstSendEntered.WaitAsync(ct);

        var replaceB = service.PutSetAsync(SetWithRow("tp-b", statementId: 4), ct);

        Assert.Equal(1, sender.CallCount);
        Assert.False(replaceB.IsCompleted);
        Assert.Equal(1, registry.Current.Revision);

        sender.ReleaseFirstSend();
        await Task.WhenAll(autoApplyA, replaceB);

        Assert.Equal(2, registry.Current.Revision);
        AssertSentInOrder(sender.Sent, firstBits: 0b1000, secondBits: 0b1_0000);
    }

    [Fact]
    public async Task CanceledBlockedSend_ShouldPropagateCancellation_AndReleaseGateForNextRevision()
    {
        var ct = TestContext.Current.CancellationToken;
        using var firstCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sender = new BlockingFirstObservationConfigurationMessageSender();
        var service = ObservationServiceFactory.CreateObservationConfigurationService(
            CreateRepository(),
            out var registry,
            sender);

        var replaceA = service.PutSetAsync(
            SetWithRow("tp-a", statementId: 3),
            firstCancellation.Token);
        await sender.FirstSendEntered.WaitAsync(ct);
        var replaceB = service.PutSetAsync(SetWithRow("tp-b", statementId: 4), ct);

        firstCancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => replaceA);
        await replaceB;

        // The only completed send is the snapshot of revision 2 (identified by its bits). One apply sends one message.
        var sent = Assert.Single(TracepointMessages(sender.Sent));
        Assert.Equal(0b1_0000, EnabledBits(sent));
        Assert.Equal(2, registry.Current.Revision);
    }

    [Fact]
    public async Task BindingCallback_ShouldRunOutsideGate_AndAllowSynchronousReplacement()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = ObservationServiceFactory.CreateObservationConfigurationService(
            CreateRepository(),
            out var registry);
        var callbackCount = 0;
        service.BindingReported += _ =>
        {
            if (Interlocked.Increment(ref callbackCount) != 1)
            {
                return;
            }

            using var callbackCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            callbackCancellation.CancelAfter(UnitTimeouts.Hang);
            service.PutSetAsync(
                    SetWithRow("tp-from-callback", statementId: 4),
                    callbackCancellation.Token)
                .GetAwaiter()
                .GetResult();
        };

        await service.PutSetAsync(SetWithRow("tp-initial", statementId: 3), ct);

        Assert.Equal(2, registry.Current.Revision);
        Assert.Equal("tp-from-callback", NoteOfTheOnlyRow(registry));
    }

    private static ProcessRepository CreateRepository()
    {
        var repository = new ProcessRepository();
        new ObservedProcessBuilder()
            .WithProcessId(ProcessId)
            .WithProject(BuildId, statementCount: 10)
            .RegisterTo(repository);
        return repository;
    }

    /// <summary>A set with only one row. The note tells the versions apart.</summary>
    private static ObservationSet SetWithRow(string note, int statementId)
        => Default(Row(ProjectStableKey, statementId).OnBuilder() with { Note = note });

    private static string NoteOfTheOnlyRow(ObservationConfigurationRegistry registry)
        => Assert.Single(registry.Current.Accepted.Sets[ObservationSet.DefaultId].Rows).Note!;

    private static void AssertSentInOrder(
        IReadOnlyList<SentObservationConfigurationMessage> sent,
        int firstBits,
        int secondBits)
    {
        // One apply sends one message. The send order is identified by the snapshot contents (the Tracepoint bits).
        Assert.Collection(
            TracepointMessages(sent),
            first => Assert.Equal(firstBits, EnabledBits(first)),
            second => Assert.Equal(secondBits, EnabledBits(second)));
    }

    private static List<IProtocolMessage> TracepointMessages(IReadOnlyList<SentObservationConfigurationMessage> sent)
        => [.. sent.Select(item => item.Message).Where(message => message is ObservationConfigurationMessage)];

    private static int EnabledBits(IProtocolMessage message)
    {
        var configuration = Assert.IsType<ObservationConfigurationMessage>(message);
        return Assert.Single(Assert.Single(configuration.ProjectSnapshots).EnabledTracepointBits);
    }
}
