using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Registration;

/// <summary>
/// Pins down the order of the announcement made all at once when a connection is established (AnnounceRegistrations) and the stability of the run id.
/// The debugger discards observation messages that arrive before registration, so "registrations before pending messages" is an order the contract depends on.
/// </summary>
public sealed class ProjectRuntimeRegistrationServiceTests
{
    [Fact]
    public void AnnounceRegistrations_ShouldPlaceRegistrationsBeforePendingMessages()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        repository.Register(CreateProjectState("ProjectA"));
        repository.Register(CreateProjectState("ProjectB"));
        var service = DebuggeeRuntimeGraphFactory.CreateRegistrationService(queue, repository);

        // Imitates what is pending from the requeue on disconnection (enqueued before the registrations)
        queue.Enqueue(new ObservationTickMessage { TickSeq = 42 });

        service.AnnounceRegistrations();

        var messages = queue.DequeueAll();
        Assert.Equal(4, messages.Count);
        Assert.IsType<ProcessRegistrationMessage>(messages[0]);
        Assert.IsType<ProjectRegistrationMessage>(messages[1]);
        Assert.IsType<ProjectRegistrationMessage>(messages[2]);
        var pending = Assert.IsType<ObservationTickMessage>(messages[3]);
        Assert.Equal(42UL, pending.TickSeq);
    }

    [Fact]
    public void AnnounceRegistrations_ShouldClaimSameRunId_OnEveryAnnounce()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var service = DebuggeeRuntimeGraphFactory.CreateRegistrationService(queue, repository);

        service.AnnounceRegistrations();
        var firstRunId = Assert.IsType<ProcessRegistrationMessage>(queue.DequeueAll().Single()).RunIdGuid;

        service.AnnounceRegistrations();
        var secondRunId = Assert.IsType<ProcessRegistrationMessage>(queue.DequeueAll().Single()).RunIdGuid;

        Assert.NotEqual(Guid.Empty, firstRunId);
        // Even when announcing again on reconnection, the run id is the same value assigned at startup (connection ≠ run)
        Assert.Equal(firstRunId, secondRunId);
    }

    private static ProjectRuntimeState CreateProjectState(string projectName)
    {
        var map = InstrumentationMapFactory.Map(
            projectName: projectName,
            projectAbsolutePath: Path.GetTempPath(),
            statements: [InstrumentationMapFactory.Statement()]);
        return new(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null);
    }
}
