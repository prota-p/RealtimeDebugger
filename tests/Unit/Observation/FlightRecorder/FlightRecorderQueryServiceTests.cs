using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>Unit tests of how the Flight Recorder reader resolves what is named (the identity of Execution Facts = run id + BuildId → aggregate) and of querying the retention window. <see cref="ProjectFlightRecorderTraceTests"/> owns the boundaries of tick ranges.</summary>
public sealed class FlightRecorderQueryServiceTests
{
    private const string StableKey = "tests/debuggees/TestProject";

    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-09-04T12:00:00+00:00");

    private static (FlightRecorderQueryService Service, ObservedProcess Process, ObservedProject Project) CreateRegistered(DebuggerHostOptions? options = null)
    {
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder()
            .WithRunId(Guid.NewGuid())
            .WithProject(Guid.NewGuid(), statementCount: 8, projectStableKey: StableKey)
            .RegisterTo(repository);
        var project = Assert.Single(process.Projects.Values);
        return (new FlightRecorderQueryService(repository, options ?? new DebuggerHostOptions()), process, project);
    }

    private static TraceHitEntry Hit(Guid buildId, int statementId)
        => new(buildId, statementId, ThreadId: 1, BaseTime, []);

    [Fact]
    public void CaptureTraceTickHistory_ShouldResolveRunIdAndBuildId_ToTheProjectRing()
    {
        var (service, process, project) = CreateRegistered();
        project.RecordTraceTick(tickSeq: 5, BaseTime, [Hit(project.BuildId, statementId: 3)], [], held: null);

        var history = service.CaptureTraceTickHistory(process.RunId, project.BuildId, fromTickSeq: 1, toTickSeq: 10);

        Assert.NotNull(history);
        Assert.Equal(3, Assert.Single(Assert.Single(history.Records).Hits()).StatementId);
    }

    [Fact]
    public void CaptureActivityTickHistory_AndSnapshot_ShouldResolveTheSameProjectRing()
    {
        var (service, process, project) = CreateRegistered();
        var words = new int[1];
        words[0] |= 1 << 3;
        project.RecordActivityDiff(words, tickSeq: 5, BaseTime);
        project.RecordTraceTick(tickSeq: 5, BaseTime, [Hit(project.BuildId, statementId: 3)], [], held: null);

        var history = service.CaptureActivityTickHistory(process.RunId, project.BuildId, fromTickSeq: 1, toTickSeq: 10);
        var snapshot = service.CaptureSnapshot(process.RunId, project.BuildId, tickSeq: 7);

        Assert.NotNull(history);
        Assert.Equal(5ul, Assert.Single(history.Diffs).TickSeq);
        Assert.NotNull(snapshot);
        Assert.Equal(5ul, snapshot.LastHitSeqOf(3));
        Assert.Equal(5ul, snapshot.LatestTraceOf(3)!.TickSeq);
        Assert.Null(service.CaptureActivityTickHistory(Guid.NewGuid(), project.BuildId, 1, 10));
        Assert.Null(service.CaptureSnapshot(process.RunId, Guid.NewGuid(), 7));
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldReturnNull_WhenRunIsUnknown_OrBuildIsNotInTheRun()
    {
        var (service, process, project) = CreateRegistered();

        Assert.Null(service.CaptureTraceTickHistory(Guid.NewGuid(), project.BuildId, 1, 10));
        Assert.Null(service.CaptureTraceTickHistory(process.RunId, Guid.NewGuid(), 1, 10));
        Assert.Null(service.CaptureTraceTickHistory(process.RunId, Guid.Empty, 1, 10));
    }

    [Fact]
    public void CaptureTraceTickHistory_ShouldReturnNull_AfterRunIsUnregistered()
    {
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder()
            .WithProject(Guid.NewGuid(), statementCount: 8, projectStableKey: StableKey)
            .RegisterTo(repository);
        var service = new FlightRecorderQueryService(repository, new DebuggerHostOptions());

        var buildId = Assert.Single(process.Projects.Values).BuildId;
        repository.Unregister(process.WebSocketClientId);

        // The window of a run that ended (disconnected) becomes unreadable once it is unregistered (the UI serves viewing after the run ends from its own snapshot).
        Assert.Null(service.CaptureTraceTickHistory(process.RunId, buildId, 1, 10));
    }

    [Fact]
    public void Retention_ShouldMirrorOptions_WithoutCopying()
    {
        var options = new DebuggerHostOptions
        {
            FlightRecorderRingTicks = 42,
            FlightRecorderMemoryLimitBytesPerProject = 1234,
            FlightRecorderTraceMemoryLimitBytesPerProject = 5678,
        };
        var (service, _, _) = CreateRegistered(options);

        Assert.Equal(42, service.Retention.RingTicks);
        Assert.Equal(1234, service.Retention.MemoryLimitBytes);
        Assert.Equal(5678, service.Retention.TraceMemoryLimitBytes);

        // Even if options is changed later, the changed value is visible (it is not copied).
        options.FlightRecorderRingTicks = 7;
        Assert.Equal(7, service.Retention.RingTicks);
    }
}
