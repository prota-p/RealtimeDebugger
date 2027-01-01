using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Observation;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

/// <summary>
/// The receiving side finds the ticks that did not arrive. The sender cannot know whether a tick arrived after handing it to the OS, so it resends on reconnect, and the second one is discarded by its number.
/// A loss in the middle is found by an inconsistency between the last received number and the "number it tried to send before" of the tick, and a loss at the end by an inconsistency between the number of the end notice and the last received number; both become a mark on the whole run.
/// </summary>
public sealed class ObservationTickProcessorDeliveryTests
{
    private static readonly Guid ClientId = Guid.Parse("c1c1c1c1-0000-4000-8000-000000000003");
    private static readonly Guid Build = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000003");
    private static readonly long At = DateTimeOffset.Parse("2026-11-17T12:00:00+00:00").ToUnixTimeMilliseconds();

    [Fact]
    public void ResentTick_ShouldBeDropped_WithoutMarkingTheRun()
    {
        var (processor, process, updates) = Create();

        processor.Process(ClientId, Tick(5));
        processor.Process(ClientId, Tick(5));
        processor.Process(ClientId, Tick(4));

        // The second one is a fact already recorded, so it is not a loss. It is recorded only once.
        Assert.Equal([5UL], updates.Select(update => update.TickSeq));
        Assert.Empty(process.Unrecorded);
        Assert.Equal(5UL, process.LastReceivedTickSeq);
    }

    [Fact]
    public void PreviousTickAfterLastReceived_ShouldMarkTicksNotReceived_FromTheFirstMissingTick()
    {
        var (processor, process, updates) = Create();

        processor.Process(ClientId, Tick(5));
        processor.Process(ClientId, Tick(9, previousTickSeq: 7));

        // Tick 7 was sent but did not arrive (it is unknown whether 6 had no contents or did not arrive, so the first loss is from 6). The tick that arrived is recorded.
        Assert.Equal([5UL, 9UL], updates.Select(update => update.TickSeq));
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.TicksNotReceived, null, null, 6UL), Assert.Single(process.Unrecorded));
        Assert.Equal([.. process.Unrecorded], updates[^1].Unrecorded);
    }

    [Fact]
    public void SkippedTickNumbers_ShouldNotBeALoss_WhenPreviousTickMatches()
    {
        var (processor, process, _) = Create();

        processor.Process(ClientId, Tick(5));
        processor.Process(ClientId, Tick(9, previousTickSeq: 5));

        // A cycle without contents is not sent, so a jump in the numbers is not itself a loss.
        Assert.Empty(process.Unrecorded);
    }

    /// <summary>
    /// The first tick of a new record has a "number it tried to send before" (after a debugger restart, or a reconnect after the retention period has passed).
    /// This debugger did not receive anything before it, so the boundary of the window is placed there, and the record does not claim to be "complete from the start".
    /// </summary>
    [Fact]
    public void FirstTickWithAPreviousNumber_ShouldStartTheRecordAtThatTick()
    {
        var (processor, process, _) = Create();

        processor.Process(ClientId, Tick(40, previousTickSeq: 39));

        var recorder = process.Projects.Values.Single().FlightRecorder;
        Assert.Equal(40ul, recorder.CaptureActivityTickHistory(1, 40).RetainedFromTickSeq);
        Assert.Empty(process.Unrecorded);
    }

    [Fact]
    public void PreviousTickNotBeforeTick_ShouldDropTheTickAsInvalid()
    {
        var (processor, process, updates) = Create();

        processor.Process(ClientId, Tick(5, previousTickSeq: 5));

        Assert.Empty(updates);
        Assert.Equal(UnrecordedObservationReason.InvalidTick, Assert.Single(process.Unrecorded).Reason);
    }

    [Fact]
    public void RunEndAfterLastReceived_ShouldMarkTicksNotReceived_AndEndAsCompleted()
    {
        var (processor, process, _) = Create();

        processor.Process(ClientId, Tick(5));
        processor.ProcessRunEnd(ClientId, new RunEndMessage { LastTickSeq = 8 });

        // The ticks up to the last one (8) have not arrived. The end notice arrived, so the way it ended is "ended with a notice".
        Assert.Equal(new UnrecordedObservation(UnrecordedObservationReason.TicksNotReceived, null, null, 6UL), Assert.Single(process.Unrecorded));
        Assert.True(process.HasEndNotice);
        Assert.Equal(new RunEnd(RunEndKind.Completed, 5UL), process.MarkEnded());
    }

    [Fact]
    public void RunEndMatchingLastReceived_ShouldEndAsCompleted_WithoutMarks()
    {
        var (processor, process, _) = Create();

        processor.Process(ClientId, Tick(5));
        processor.ProcessRunEnd(ClientId, new RunEndMessage { LastTickSeq = 5 });

        Assert.Empty(process.Unrecorded);
        Assert.Equal(new RunEnd(RunEndKind.Completed, 5UL), process.MarkEnded());
    }

    /// <summary>
    /// The current set is the one in the configuration when the tick is processed. The first tick gives the state at the start of the record (it is not recorded),
    /// and only the record of the first tick processed after the switch has "switched". It is recorded even for a tick without trace events.
    /// </summary>
    [Fact]
    public void TickProcessedAfterTheCurrentSetSwitched_ShouldCarryTheSwitch()
    {
        var acceptedObservationConfiguration = new ObservationConfigurationRegistry();
        var (processor, process, _) = Create(acceptedObservationConfiguration);
        var project = process.Projects[Build];

        processor.Process(ClientId, Tick(5));
        Assert.Equal(new ObservationSetRef("default", "default"), project.CurrentSet);
        Assert.Empty(project.FlightRecorder.Capture().TraceTickRecords);

        acceptedObservationConfiguration.Replace(AcceptedObservationConfiguration.Empty.WithSet(new ObservationSet("checkout", "Checkout", [])).WithCurrentSet("checkout"));
        processor.Process(ClientId, Tick(6));
        processor.Process(ClientId, Tick(7));

        var record = Assert.Single(project.FlightRecorder.Capture().TraceTickRecords);
        Assert.Equal((6ul, new ObservationSetRef("checkout", "Checkout")), (record.TickSeq, record.CurrentSet));
        Assert.Equal("checkout", project.CurrentSet?.SetId);
    }

    [Fact]
    public void DisconnectWithoutRunEnd_ShouldEndAsDisconnected_AfterTheLastReceivedTick()
    {
        var (processor, process, _) = Create();

        processor.Process(ClientId, Tick(5));

        // It disconnected without an end notice. What comes after tick 5 is unknown (this is a way of ending, not a permanent mark; it goes away on reconnect).
        Assert.Equal(new RunEnd(RunEndKind.Disconnected, 5UL), process.MarkEnded());
        Assert.Empty(process.Unrecorded);
    }

    private static (ObservationTickProcessor Processor, ObservedProcess Process, List<ObservationTickUpdateCopy> Updates) Create(ObservationConfigurationRegistry? acceptedObservationConfiguration = null)
    {
        var repository = new ProcessRepository();
        var process = new ObservedProcessBuilder()
            .WithWebSocketClientId(ClientId)
            .WithProject(Build, statementCount: 32, projectStableKey: "src/P0")
            .RegisterTo(repository);
        var processor = ObservationServiceFactory.CreateObservationTickProcessor(repository, ObservationServiceFactory.CreateNoticeStore(), acceptedObservationConfiguration: acceptedObservationConfiguration);
        var updates = new List<ObservationTickUpdateCopy>();
        processor.SetObservationTickCallback(new CopyingCallback(updates));
        return (processor, process, updates);
    }

    private static ObservationTickMessage Tick(ulong tickSeq, ulong? previousTickSeq = null)
    {
        var message = new ObservationTickMessage { TickSeq = tickSeq, TimestampUnixMs = At + (long)tickSeq };
        if (previousTickSeq is { } previous)
        {
            message.PreviousTickSeq = previous;
        }

        var snapshot = new ProjectExecutionActivitySnapshot { BuildIdGuid = Build };
        snapshot.ExecutedBits.Add(0b1);
        message.ExecutionActivitySnapshots.Add(snapshot);
        return message;
    }

    private sealed record ObservationTickUpdateCopy(ulong TickSeq, IReadOnlyList<UnrecordedObservation> Unrecorded);

    private sealed class CopyingCallback(List<ObservationTickUpdateCopy> updates) : IObservationTickCallback
    {
        public void OnObservationTick(ObservationTickUpdate update)
            => updates.Add(new ObservationTickUpdateCopy(update.TickSeq, update.Unrecorded));
    }
}
