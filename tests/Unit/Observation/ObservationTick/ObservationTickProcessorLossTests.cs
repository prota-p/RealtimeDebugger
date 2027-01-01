using Google.Protobuf;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Notices;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;

using WaitEndReason = RealtimeDebugger.Protocol.Messages.WaitEndReason;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

/// <summary>
/// Observations discarded in tick processing are not silent. The scope of the mark is decided by the attribution known when it was discarded.
/// </summary>
/// <remarks>
/// A loss whose project is known is an Observation Loss of that project (origin debugger). Records whose project is unknown, a BuildId that is not registered, and a broken tick are
/// a mark on the whole run (Unrecorded; a permanent fact, so no Notice is issued and it is carried in the tick update). A connection whose run is unknown is a Notice to the debugger.
/// </remarks>
public sealed class ObservationTickProcessorLossTests
{
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000002");

    /// <summary>The wall-clock time of a hit (UNIX microseconds). 0 is "a broken record without a time", so a valid hit must always have it.</summary>
    private const long HitTimeMicros = 1_787_968_800_000_000;
    private static readonly Guid BuildA = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001");
    private static readonly Guid BuildB = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");
    private static readonly Guid UnknownBuild = Guid.Parse("eeeeeeee-0000-4000-8000-000000000009");
    private static readonly long At = DateTimeOffset.Parse("2026-11-15T12:00:00+00:00").ToUnixTimeMilliseconds();

    [Fact]
    public void HitOfUnregisteredBuild_ShouldMarkTheRun_AndNotTaintRegisteredProjects()
    {
        var (processor, process, notices, callback) = Create(BuildA, BuildB);
        var first = Tick(5, BuildA);
        first.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = UnknownBuild, StatementId = 0 });
        var second = Tick(6, BuildA);
        second.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = UnknownBuild, StatementId = 0 });

        processor.Process(ClientId, first);
        processor.Process(ClientId, second);

        // A hit of a BuildId that is not registered certainly belongs to none of the registered projects. No loss is put on the registered projects.
        Assert.All(callback.Updates, update => Assert.Empty(update.Losses));

        // There is one mark on the whole run per reason × BuildId, and it has the tick where it was first seen. It is a permanent fact, so no Notice is issued, and it reaches the readers in the tick update.
        var unrecorded = Assert.Single(process.Unrecorded);
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, UnknownBuild, null, 5UL), unrecorded);
        Assert.Equal([unrecorded], callback.Updates[^1].Unrecorded);
        Assert.Empty(notices.GetNotices());
    }

    [Fact]
    public void UnknownTraceEventKind_ShouldBeRecordedAsDebuggerLoss_OfThatProject()
    {
        // A trace event without a kind (oneof) is a version mismatch. It is counted as a loss of that project without deciding whether it is a hit or a wait
        var (processor, _, _, callback) = Create(BuildA);
        var message = Tick(7, BuildA);
        message.TraceEvents.Add(new TraceEvent { BuildIdGuid = BuildA, StatementId = 1, TimestampUnixMicros = HitTimeMicros, Seq = 1 });

        processor.Process(ClientId, message);

        var update = Assert.Single(callback.Updates);
        Assert.Empty(update.Events);
        Assert.Equal(
            ObservationLossEntry.FromDebugger(BuildA, ObservationLossKind.TraceEvent, ObservationLossReason.UnknownTraceEventKind, 7, count: 1),
            Assert.Single(update.Losses));
    }

    [Fact]
    public void HitWithBrokenBuildId_ShouldMarkTheRunOnce_WithoutDuplicatingIntoProjects()
    {
        var (processor, process, _, callback) = Create(BuildA, BuildB);
        var message = Tick(8, BuildA, BuildB);
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildId = ByteString.CopyFrom(1, 2, 3), StatementId = 0 });
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildId = ByteString.CopyFrom(4, 5, 6), StatementId = 0 });

        processor.Process(ClientId, message);

        // It is unknown which project the hits belong to (this does not happen with a proper debuggee). One fact is not duplicated per project; it becomes one mark on the whole run.
        var update = Assert.Single(callback.Updates);
        Assert.Empty(update.Losses);
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, null, null, 8UL), Assert.Single(process.Unrecorded));
    }

    /// <summary>For a hit or wait of a statement not in the Map (an inconsistency between the rewriter and the Map), it cannot be said which line it records. It is not silently kept without being foldable into the latest values; it becomes a mark on the run as a broken record.</summary>
    [Fact]
    public void RecordsForStatementOutsideTheMap_ShouldBeDropped_AndMarkTheRun()
    {
        var (processor, process, notices, callback) = Create(BuildA);
        var message = Tick(30, BuildA);
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = BuildA, StatementId = 32 });
        message.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  TimestampUnixMicros = HitTimeMicros, BuildIdGuid = BuildA, StatementId = 31 });
        message.TraceEvents.Add(new TraceEvent { TimestampUnixMicros = HitTimeMicros, BuildIdGuid = BuildA, StatementId = 99, WaitStart = new WaitStartBody() });

        processor.Process(ClientId, message);

        var update = Assert.Single(callback.Updates);
        Assert.Equal(31, Assert.Single(update.Events).StatementId);
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, null, null, 30UL), Assert.Single(process.Unrecorded));
        Assert.Empty(notices.GetNotices());
    }

    [Fact]
    public void TickWithBrokenTimestamp_ShouldBeDropped_AndMarkTheRun()
    {
        var (processor, process, notices, callback) = Create(BuildA);
        var message = Tick(9, BuildA);
        message.TimestampUnixMs = long.MaxValue;

        processor.Process(ClientId, message);

        Assert.Empty(callback.Updates);
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.InvalidTick, null, null, 9UL), Assert.Single(process.Unrecorded));
        Assert.Empty(notices.GetNotices());
    }

    /// <summary>The time and the waited time have presence. A tick without a time is a mark on the run, and a trace event without a time or a wait end without a waited time is discarded as a broken record (never let them claim to be 0 or the year 1970).</summary>
    [Fact]
    public void MissingTimesAndWaitMs_ShouldNotBeRecordedAsZero_ButMarkTheRun()
    {
        var (processor, process, _, callback) = Create(BuildA);
        var noTime = Tick(20, BuildA);
        noTime.ClearTimestampUnixMs();
        var brokenRecords = Tick(21, BuildA);
        brokenRecords.TraceEvents.Add(new TraceEvent { Hit = new TraceHitBody(),  BuildIdGuid = BuildA, StatementId = 0 });
        brokenRecords.TraceEvents.Add(new TraceEvent
        {
            BuildIdGuid = BuildA, StatementId = 1, TimestampUnixMicros = HitTimeMicros, WaitEnd = new WaitEndBody { Reason = WaitEndReason.Elapsed },
        });

        processor.Process(ClientId, noTime);
        processor.Process(ClientId, brokenRecords);

        var update = Assert.Single(callback.Updates);
        Assert.Equal(21UL, update.TickSeq);
        Assert.Empty(update.Events);
        Assert.Equal(
            [
                new UnrecordedObservation(UnrecordedObservationReason.InvalidTick, null, null, 20UL),
                new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, null, null, 21UL),
            ],
            process.Unrecorded);
    }

    [Fact]
    public void TickFromUnregisteredConnection_ShouldReportDebuggerNotice_OncePerConnection()
    {
        var (processor, _, notices, callback) = Create(BuildA);
        var otherClient = Guid.NewGuid();

        processor.Process(otherClient, Tick(1, BuildA));
        processor.Process(otherClient, Tick(2, BuildA));

        Assert.Empty(callback.Updates);
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.ObservationNotRecorded, notice.Kind);
        Assert.Null(notice.RunId);
    }

    [Fact]
    public void ProjectCarryingOnlyLoss_ShouldBeInTheUpdate_SoThatReadersCanAttributeIt()
    {
        var (processor, _, _, callback) = Create(BuildA, BuildB);

        // B carries no Layer 1 activity, only a Source Loss.
        var message = Tick(10, BuildA);
        message.SourceLosses.Add(new SourceLoss { BuildIdGuid = BuildB, Kind = SourceLossKind.TraceEvent, FromTickSeq = 9, ToTickSeq = 10, Count = 3 });

        processor.Process(ClientId, message);

        var update = Assert.Single(callback.Updates);
        Assert.Equal([BuildA, BuildB], update.ProjectBuildIds.Order());
        Assert.Equal(ObservationLossEntry.FromSource(BuildB, ObservationLossKind.TraceEvent, 9, 10, 3), Assert.Single(update.Losses));
    }

    [Fact]
    public void ExecutedBitsLongerThanTheMap_ShouldBeRecordedAsActivityLoss_EveryTick()
    {
        var (processor, _, _, callback) = Create(BuildA);
        var first = Tick(11, BuildA);
        first.ExecutionActivitySnapshots[0].ExecutedBits.Add(0b1);
        var second = Tick(12, BuildA);
        second.ExecutionActivitySnapshots[0].ExecutedBits.Add(0b1);

        processor.Process(ClientId, first);
        processor.Process(ClientId, second);

        // The excess cannot be assigned to a statement. Even though it is logged once, the loss is recorded for each tick.
        Assert.Collection(
            callback.Updates,
            update => Assert.Equal(ObservationLossReason.OversizedExecutedBits, Assert.Single(update.Losses).Reason),
            update => Assert.Equal(ObservationLossReason.OversizedExecutedBits, Assert.Single(update.Losses).Reason));
    }

    [Fact]
    public void DeliveryThatFails_ShouldLeaveAnInternalInconsistencyNoticeForTheRun_OnlyOnce()
    {
        var (processor, process, notices, _) = Create(BuildA);
        processor.SetObservationTickCallback(new ThrowingCallback());

        processor.Process(ClientId, Tick(5, BuildA));
        processor.Process(ClientId, Tick(6, BuildA));

        // When the delivery mechanism fails, it is unknown which reader (the session files, the screen) was not reached. The records are in the Flight Recorder, so it is not a mark on the run.
        var notice = Assert.Single(notices.GetNotices());
        Assert.Equal(NoticeKind.InternalInconsistency, notice.Kind);
        Assert.Equal(process.RunId, notice.RunId);
        Assert.Empty(process.Unrecorded);
    }

    private static (ObservationTickProcessor Processor, ObservedProcess Process, RealtimeDebugger.Observation.Application.Problems.NoticeStore Notices, CapturingCallback Callback) Create(params Guid[] buildIds)
    {
        var repository = new ProcessRepository();
        var builder = new ObservedProcessBuilder().WithWebSocketClientId(ClientId);
        var index = 0;
        foreach (var buildId in buildIds)
        {
            // The Map has 32 statements (one word of executed bits).
            builder.WithProject(buildId, statementCount: 32, projectStableKey: $"src/P{index++}");
        }

        var process = builder.RegisterTo(repository);
        var notices = ObservationServiceFactory.CreateNoticeStore();
        var processor = ObservationServiceFactory.CreateObservationTickProcessor(repository, notices);
        var callback = new CapturingCallback();
        processor.SetObservationTickCallback(callback);
        return (processor, process, notices, callback);
    }

    /// <summary>A tick that carries Layer 1 in which statement 0 was executed for each of the given projects.</summary>
    private static ObservationTickMessage Tick(ulong tickSeq, params Guid[] activeBuildIds)
    {
        var message = new ObservationTickMessage { TickSeq = tickSeq, TimestampUnixMs = At + (long)tickSeq };
        foreach (var buildId in activeBuildIds)
        {
            var snapshot = new ProjectExecutionActivitySnapshot { BuildIdGuid = buildId };
            snapshot.ExecutedBits.Add(0b1);
            message.ExecutionActivitySnapshots.Add(snapshot);
        }

        return message;
    }

    private sealed record CapturedUpdate(
        ulong TickSeq,
        IReadOnlyList<Guid> ProjectBuildIds,
        IReadOnlyList<TraceEventEntry> Events,
        IReadOnlyList<ObservationLossEntry> Losses,
        IReadOnlyList<UnrecordedObservation> Unrecorded);

    private sealed class CapturingCallback : IObservationTickCallback
    {
        public List<CapturedUpdate> Updates { get; } = [];

        public void OnObservationTick(ObservationTickUpdate update)
            => Updates.Add(new CapturedUpdate(
                update.TickSeq,
                [.. update.EnumerateProjectActivities().Select(activity => activity.BuildId)],
                update.Events,
                update.Losses,
                update.Unrecorded));
    }

    private sealed class ThrowingCallback : IObservationTickCallback
    {
        public void OnObservationTick(ObservationTickUpdate update) => throw new InvalidOperationException("Simulated delivery failure.");
    }
}
