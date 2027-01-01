using RealtimeDebugger.Tests.Fixtures.Observation;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Registration;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Registration.ProcessRegistrationServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Registration;

public sealed class ProcessRegistrationServiceTests
{
    private static readonly Guid OtherBuildId = Guid.Parse("8a300bbb-57cf-489a-90e8-f7fa25c609ab");

    public static TheoryData<Guid, Guid> InvalidBuildIdentities => new()
    {
        { Guid.Empty, BuildId },
        { BuildId, Guid.Empty },
        { BuildId, OtherBuildId },
    };

    [Fact]
    public async Task RegisterProjectAsync_ShouldRegisterProject_WhenBuildIdsMatch()
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        RegisterProcess(service);
        var map = MapOf(BuildId);

        var registered = await service.RegisterProjectAsync(CreateProjectRegistration(BuildId, map), ClientId);

        Assert.NotNull(registered);
        Assert.Same(registered, repository.GetProject(RunId, BuildId));
        Assert.Equal(ProjectStableKey, registered.ProjectStableKey);
    }

    [Fact]
    public async Task RegisterProjectAsync_ShouldKeepBothBuilds_WhenSameProjectHasDifferentMatchingBuilds()
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        RegisterProcess(service);
        var firstMap = MapOf(BuildId);
        var secondMap = MapOf(OtherBuildId);

        var first = await service.RegisterProjectAsync(CreateProjectRegistration(BuildId, firstMap), ClientId);
        var second = await service.RegisterProjectAsync(CreateProjectRegistration(OtherBuildId, secondMap), ClientId);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(2, repository.GetProjects(RunId).Count());
        Assert.Same(first, repository.GetProject(RunId, BuildId));
        Assert.Same(second, repository.GetProject(RunId, OtherBuildId));
    }

    [Theory]
    [MemberData(nameof(InvalidBuildIdentities))]
    public async Task RegisterProjectAsync_ShouldSkipProject_WhenBuildIdentityIsInvalid(
        Guid registrationBuildId,
        Guid mapBuildId)
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        RegisterProcess(service);
        var map = MapOf(mapBuildId);

        var registered = await service.RegisterProjectAsync(CreateProjectRegistration(registrationBuildId, map), ClientId);

        Assert.Null(registered);
        Assert.Empty(repository.GetProjects(RunId));
    }

    /// <summary>A rejected project registration becomes a Notice to the run. BuildId comes from the registration message, and ProjectStableKey is included only when the Map could be read.</summary>
    [Fact]
    public async Task RegisterProjectAsync_ShouldReportRegistrationRejectedNotice_WhenBuildIdentityIsInvalid()
    {
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = CreateService(repository, notices);
        RegisterProcess(service);
        var map = MapOf(OtherBuildId);

        Assert.Null(await service.RegisterProjectAsync(CreateProjectRegistration(BuildId, map), ClientId));

        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.RegistrationRejected, notice.Kind);
        Assert.Equal((RunId, BuildId, ProjectStableKey), (notice.RunId, notice.BuildId, notice.ProjectStableKey));
        Assert.Contains("does not match", notice.Detail);
    }

    /// <summary>The mark of the rejection is left before the log. Even if the logger throws, the Notice of the rejection remains.</summary>
    [Fact]
    public async Task RegisterProjectAsync_ShouldLeaveTheRejectionNotice_EvenWhenLoggingFails()
    {
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = CreateService(repository, notices, logger: new FailingLogger<ProcessRegistrationService>(LogLevel.Warning, failures: 1));
        RegisterProcess(service);
        var map = MapOf(OtherBuildId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterProjectAsync(CreateProjectRegistration(BuildId, map), ClientId));

        Assert.Equal(NoticeKind.RegistrationRejected, Assert.Single(notices.GetNotices()).Kind);
    }

    /// <summary>When a project registration is rejected, the record of the run also keeps the fact that the project is not recorded for the whole period of the run (there is only one Notice, for the rejection).</summary>
    [Fact]
    public async Task RegisterProjectAsync_ShouldMarkTheRunAsNotRecordingTheProject_WhenRejected()
    {
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = CreateService(repository, notices);
        var process = RegisterProcess(service);
        var map = MapOf(OtherBuildId);

        Assert.Null(await service.RegisterProjectAsync(CreateProjectRegistration(BuildId, map), ClientId));

        var unrecorded = Assert.Single(process.Unrecorded);
        Assert.Equal((UnrecordedObservationReason.ProjectRejected, (Guid?)BuildId, (ulong?)null), (unrecorded.Reason, unrecorded.BuildId, unrecorded.FirstTickSeq));
        Assert.Single(notices.GetNotices());
    }

    /// <summary>A rejection because the Map cannot be read cannot have a ProjectStableKey (null). The destination goes only as far as the run and BuildId.</summary>
    [Fact]
    public async Task RegisterProjectAsync_ShouldReportRegistrationRejectedNotice_WithoutProjectKey_WhenMapIsMissing()
    {
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = CreateService(repository, notices);
        RegisterProcess(service);
        var registration = CreateProjectRegistration(BuildId, MapOf(BuildId));
        registration.InstrumentationMapBytes = [];

        Assert.Null(await service.RegisterProjectAsync(registration, ClientId));

        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.RegistrationRejected, notice.Kind);
        Assert.Equal((RunId, BuildId), (notice.RunId, notice.BuildId));
        Assert.Null(notice.ProjectStableKey);
    }

    [Fact]
    public void RegisterProcess_ShouldRejectRegistration_WhenRunIdIsMissing()
    {
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = CreateService(repository, notices);

        // The run id is a required item of the run contract. A registration that does not state it is not accepted, and is not kept in the repository either
        Assert.Throws<InvalidDataException>(() => service.RegisterProcess(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "RegistrationTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
            },
            Guid.NewGuid(),
            ConnectionPeer.Unknown()));
        Assert.Empty(repository.GetAll());

        // A rejected process has no run, so there is no destination (it goes to the debugger).
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.RegistrationRejected, notice.Kind);
        Assert.Null(notice.RunId);
        Assert.Contains("RunId must not be empty", notice.Detail);
    }

    /// <summary>A registration without the start time of the run must not claim the year 1970 (a broken or fake peer). It is rejected and left in a Notice.</summary>
    [Fact]
    public void RegisterProcess_ShouldRejectRegistration_WhenRunStartTimeIsMissing()
    {
        var repository = new ProcessRepository();
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var service = CreateService(repository, notices);

        Assert.Throws<InvalidDataException>(() => service.RegisterProcess(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "RegistrationTestProcess",
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = RunId,
            },
            ClientId,
            ConnectionPeer.Unknown()));
        Assert.Empty(repository.GetAll());
        Assert.Contains("run start time", Assert.Single(notices.GetNotices()).Detail);
    }

    [Fact]
    public void RegisterProcess_ShouldExposeRunIdentityMetadata()
    {
        var repository = new ProcessRepository();
        var service = CreateService(repository);
        var runId = Guid.NewGuid();

        var observedProcess = service.RegisterProcess(
            new ProcessRegistrationMessage
            {
                ProcessId = ProcessId,
                ProcessName = "RegistrationTestProcess",
                RunStartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                CommandLineArgs = string.Empty,
                MachineName = "TestMachine",
                RunIdGuid = runId,
                EntryAssemblyName = "RegistrationTestAssembly",
                UserLabel = "label-a",
            },
            Guid.NewGuid(),
            ConnectionPeer.Unknown());

        Assert.Equal(runId, observedProcess.RunId);
        Assert.Equal("RegistrationTestAssembly", observedProcess.EntryAssemblyName);
        Assert.Equal("label-a", observedProcess.UserLabel);
    }
}
