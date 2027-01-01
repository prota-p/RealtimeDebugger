using RealtimeDebugger.Observation.Domain.Models.Processes;
using static RealtimeDebugger.Tests.Unit.Observation.Registration.ProcessRegistrationServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

/// <summary>When the same run reconnects, the record (the projects, the windows of both layers, the Latest Recorded Values) stays in use without being recreated, and only the connection and the end are replaced.</summary>
public sealed class ProcessRegistrationServiceReconnectTests
{
    private static readonly Guid SecondClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000009");

    [Fact]
    public async Task Reconnect_ShouldKeepTheRunAndItsProjects_WhenTheSameRunRegistersAgain()
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        var process = RegisterProcess(service);
        var map = MapOf(BuildId);
        var project = await service.RegisterProjectAsync(CreateProjectRegistration(BuildId, map), ClientId);

        var ended = service.UnregisterProcess(ClientId);
        Assert.Same(process, ended);
        Assert.Equal(RunEndKind.Disconnected, process.End?.Kind);

        var reconnected = RegisterProcess(service, SecondClientId);
        var reregistered = await service.RegisterProjectAsync(CreateProjectRegistration(BuildId, map), SecondClientId);

        // Recreating it would discard the windows and the Latest Recorded Values so far, and the new record would claim to be "complete from the start".
        Assert.Same(process, reconnected);
        Assert.Same(project, reregistered);
        Assert.Null(process.End);
        Assert.Same(process, service.GetProcessByClientId(SecondClientId));
        Assert.Same(process, service.GetProcess(RunId));
    }

    [Fact]
    public void StaleDisconnect_ShouldBeIgnored_WhenTheRunReconnectedFirst()
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        var process = RegisterProcess(service);

        // The re-registration arrived before the disconnect handling of the old connection.
        Assert.Same(process, RegisterProcess(service, SecondClientId));
        Assert.Null(service.UnregisterProcess(ClientId));

        Assert.Null(process.End);
        Assert.Same(process, service.GetProcess(RunId));
    }

    [Fact]
    public void CompletedRun_ShouldNotBeKept_ForReconnect()
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        var process = RegisterProcess(service);
        process.RecordEndNotice(lastTickSeq: null);

        service.UnregisterProcess(ClientId);

        // A run that ended with an end notice is not reconnected. A registration with the same run id starts as a new record.
        Assert.Equal(RunEndKind.Completed, process.End?.Kind);
        Assert.NotSame(process, RegisterProcess(service, SecondClientId));
    }

    [Fact]
    public void DisconnectedRun_ShouldBeReleased_AfterTheRetention()
    {
        var repository = new ProcessRepository();
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-11-17T12:00:00+00:00"));
        var service = CreateService(repository, timeProvider: clock);
        var process = RegisterProcess(service);
        service.UnregisterProcess(ClientId);

        clock.Advance(new RealtimeDebugger.Observation.Public.DebuggerHostOptions().DisconnectedRunRetention + TimeSpan.FromSeconds(1));

        // After the period passes, it is let go (the memory of the windows of both layers is returned). A registration after that starts as a new record.
        Assert.NotSame(process, RegisterProcess(service, SecondClientId));
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan duration) => _now += duration;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
