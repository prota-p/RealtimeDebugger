using System.Diagnostics;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Transport;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>The usage a tick carries (Observation Usage): the time measured per hit summed by statement and by thread, the number of trace events attempted to be appended, the size before trimming, and the cycle time.</summary>
public sealed class ObservationUsageEmitTests
{
    // 1 millisecond in Stopwatch ticks
    private static readonly long TicksPerMillisecond = Stopwatch.Frequency / 1000;

    [Fact]
    public void Capture_ShouldMeasureTheTimeSpentTakingValues()
    {
        var buffer = new TraceEventBuffer();
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(ProjectRuntimeStateFactory.Create(8, 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, buffer);
        projectState.ApplyTracepointSnapshot([0b1000]);

        // A value whose summary (ToString) takes 20 ms. What is measured is the part that takes the values, so the time taken is 20 ms or more.
        orchestrator.RecordTraceValues(3, runtimeInstance, [new SlowToStringValue(TimeSpan.FromMilliseconds(20))]);

        var record = Assert.Single(buffer.DrainAll().Records);
        Assert.InRange(record.CaptureTicks, 20 * TicksPerMillisecond, 60_000 * TicksPerMillisecond);
    }

    [Fact]
    public void Usage_ShouldSumCaptureTimeByStatementAndByThread()
    {
        var (emitter, buffer, queue, projectState) = CreateEmitter(new TraceEventBuffer());

        buffer.AppendHit(Hit(projectState, statementId: 4, threadId: 101, captureMilliseconds: 3));
        buffer.AppendHit(Hit(projectState, statementId: 4, threadId: 102, captureMilliseconds: 5));
        buffer.AppendHit(Hit(projectState, statementId: 5, threadId: 101, captureMilliseconds: 7));
        emitter.Emit(tickSeq: 1);

        var usage = SingleTick(queue).Usage;
        var project = Assert.Single(usage.CaptureTimes);
        Assert.Equal(projectState.BuildId, project.BuildIdGuid);
        Assert.Equal(2, project.Statements.Count);
        var statement4 = Assert.Single(project.Statements, statement => statement.StatementId == 4);
        AssertMilliseconds(8, statement4.TotalNanos);
        AssertMilliseconds(5, statement4.LongestNanos);
        var statement5 = Assert.Single(project.Statements, statement => statement.StatementId == 5);
        AssertMilliseconds(7, statement5.TotalNanos);
        AssertMilliseconds(7, statement5.LongestNanos);

        Assert.Equal(2, usage.ThreadCaptureTimes.Count);
        AssertMilliseconds(10, Assert.Single(usage.ThreadCaptureTimes, thread => thread.ThreadId == 101).TotalNanos);
        AssertMilliseconds(5, Assert.Single(usage.ThreadCaptureTimes, thread => thread.ThreadId == 102).TotalNanos);
    }

    [Fact]
    public void Usage_ShouldSurviveTheWire()
    {
        var (emitter, buffer, queue, projectState) = CreateEmitter(new TraceEventBuffer());
        emitter.ReportCycle(TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(100));
        buffer.AppendHit(Hit(projectState, statementId: 4, threadId: 101, captureMilliseconds: 3));
        emitter.Emit(tickSeq: 1);
        var sent = SingleTick(queue);

        var codec = new ProtobufEnvelopeCodec();
        var received = Assert.IsType<ObservationTickMessage>(codec.Decode(codec.Encode(sent)));

        Assert.Equal(sent.Usage, received.Usage);
        Assert.True(received.Usage.HasTickBytes);
        Assert.Equal(projectState.BuildId, Assert.Single(received.Usage.CaptureTimes).BuildIdGuid);
    }

    [Fact]
    public void Usage_ShouldCountAttemptedTraceEvents_IncludingTheOnesDroppedByTheBuffer()
    {
        var (emitter, buffer, queue, projectState) = CreateEmitter(new TraceEventBuffer(capacity: 2));

        // 5 events against a limit of 2. 3 overflow and are discarded. The usage is the number attempted (5 / 2), so it can say that 100% was exceeded.
        for (var i = 0; i < 5; i++)
        {
            buffer.AppendHit(Hit(projectState, statementId: 4, threadId: 101, captureMilliseconds: 1));
        }

        emitter.Emit(tickSeq: 1);

        var tick = SingleTick(queue);
        Assert.Equal(5, tick.Usage.TraceEventCount);
        Assert.Equal(2, tick.Usage.TraceEventLimit);

        // The time of discarded hits is not included (there is no record): 2 ms for the 2 that remain
        AssertMilliseconds(2, Assert.Single(Assert.Single(tick.Usage.CaptureTimes).Statements).TotalNanos);
    }

    [Fact]
    public void Usage_ShouldReportTickBytes_AsTheEncodedSizeOfTheTick()
    {
        var (emitter, buffer, queue, projectState) = CreateEmitter(new TraceEventBuffer());
        buffer.AppendHit(Hit(projectState, statementId: 4, threadId: 101, captureMilliseconds: 1));
        emitter.Emit(tickSeq: 1);

        // The size is measured including the usage field, and does not change when it is written after measuring (for a tick that was not trimmed, it is the size of the sent message itself)
        var tick = SingleTick(queue);
        Assert.True(tick.Usage.HasTickBytes);
        Assert.Equal((uint)tick.CalculateSize(), tick.Usage.TickBytes);
        Assert.Equal((uint)ObservationTickSizeLimiter.MaxTickBytes, tick.Usage.TickByteLimit);
    }

    [Fact]
    public void Usage_ShouldReportTickBytesBeforeTrimming_WhenTheTickExceedsTheMessageLimit()
    {
        var (emitter, buffer, queue, projectState) = CreateEmitter(new TraceEventBuffer());

        // 20 values of 1 MB each (20 MB in total). They exceed the limit (16 MB), so the tail is removed.
        var large = new string('x', 1024 * 1024);
        for (var i = 0; i < 20; i++)
        {
            buffer.AppendHit(new TraceHitRecord(
                projectState.BuildId, 4, 101, 0, [new TraceValueNode("value", "System.String", large, TraceValueKind.String)]));
        }

        emitter.Emit(tickSeq: 1);

        // It says the size before trimming, so the number exceeds the limit (it can say by what % it was exceeded). The sent message fits within the limit.
        var tick = SingleTick(queue);
        Assert.InRange(tick.Usage.TickBytes, 20u * 1024 * 1024, 21u * 1024 * 1024);
        Assert.InRange(tick.CalculateSize(), 1, ObservationTickSizeLimiter.MaxTickBytes);
        Assert.InRange(new ProtobufEnvelopeCodec().Encode(tick).Length, 1, WebSocketMessageBroker.MaxMessageBytes);
        Assert.Equal(20, tick.Usage.TraceEventCount);
    }

    [Fact]
    public void Usage_ShouldNotReportTickBytes_WhenTheTickHasNoTraceEvents()
    {
        var (emitter, _, queue, projectState) = CreateEmitter(new TraceEventBuffer());
        projectState.RecordStatementExecution(2);
        emitter.Emit(tickSeq: 1);

        // The size of a tick without trace events is not measured (it does not say "0 bytes")
        var usage = SingleTick(queue).Usage;
        Assert.False(usage.HasTickBytes);
        Assert.Equal(0, usage.TraceEventCount);
        Assert.Empty(usage.CaptureTimes);
        Assert.Empty(usage.ThreadCaptureTimes);
    }

    [Fact]
    public void Usage_ShouldCarryTheLongestCycleSinceThePreviousTick_AndThenForgetIt()
    {
        var (emitter, _, queue, _) = CreateEmitter(new TraceEventBuffer());
        var interval = TimeSpan.FromMilliseconds(100);

        // After 2 cycles that could not send a tick (30 ms and 250 ms), the next tick carries the longer one
        emitter.ReportCycle(TimeSpan.FromMilliseconds(30), interval);
        emitter.ReportCycle(TimeSpan.FromMilliseconds(250), interval);
        emitter.Emit(tickSeq: 3);

        var first = SingleTick(queue).Usage;
        Assert.Equal(250_000_000, first.LongestCycleNanos);
        Assert.Equal(100_000_000, first.CycleIntervalNanos);

        // The next tick says only the cycles after that
        emitter.ReportCycle(TimeSpan.FromMilliseconds(40), interval);
        emitter.Emit(tickSeq: 4);

        Assert.Equal(40_000_000, SingleTick(queue).Usage.LongestCycleNanos);
    }

    private static (RuntimeObservationEmitter Emitter, TraceEventBuffer Buffer, OutboundMessageQueue Queue, ProjectRuntimeState Project) CreateEmitter(
        TraceEventBuffer buffer)
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(ProjectRuntimeStateFactory.Create(8));
        var emitter = new RuntimeObservationEmitter(
            repository, buffer, new StoppedThreadRegistry(), queue, TimeProvider.System, InstrumentationLog.Disabled);
        return (emitter, buffer, queue, projectState);
    }

    private static TraceHitRecord Hit(ProjectRuntimeState projectState, int statementId, int threadId, int captureMilliseconds)
        => new(projectState.BuildId, statementId, threadId, 0, [], 0, watchLocalIndexes: null, captureTicks: captureMilliseconds * TicksPerMillisecond);

    private static ObservationTickMessage SingleTick(OutboundMessageQueue queue)
        => Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));

    // Allows rounding in the conversion from ticks (up to 1 microsecond)
    private static void AssertMilliseconds(int expectedMilliseconds, long actualNanos)
        => Assert.InRange(actualNanos, (expectedMilliseconds * 1_000_000L) - 1_000, (expectedMilliseconds * 1_000_000L) + 1_000);

    private sealed class SlowToStringValue(TimeSpan delay)
    {
        public override string ToString()
        {
            Thread.Sleep(delay);
            return "slow";
        }
    }
}
