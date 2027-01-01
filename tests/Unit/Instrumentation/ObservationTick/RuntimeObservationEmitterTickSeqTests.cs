using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;

using StoppedThread = RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints.StoppedThread;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>The "number previously attempted to send" that a tick carries. The receiver finds ticks that did not arrive by the inconsistency between this and the number it last received.</summary>
public sealed class RuntimeObservationEmitterTickSeqTests
{
    [Fact]
    public void Emit_ShouldCarryPreviousTickSeq_SkippingCyclesWithoutContent()
    {
        var (emitter, queue, traceEvents, _, buildId, _) = CreateEmitter();

        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 100, 0, [])));
        emitter.Emit(tickSeq: 1);
        emitter.Emit(tickSeq: 2);
        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 101, 0, [])));
        emitter.Emit(tickSeq: 3);

        var ticks = queue.DequeueAll().Cast<ObservationTickMessage>().ToList();
        Assert.Equal([1UL, 3UL], ticks.Select(tick => tick.TickSeq));

        // The first tick of a run has no previous number. A cycle without content (tick 2) is not sent, so it is not counted (a gap in the numbers is not in itself a loss).
        Assert.False(ticks[0].HasPreviousTickSeq);
        Assert.Equal(1UL, ticks[1].PreviousTickSeq);
        Assert.Equal(3UL, emitter.LastAttemptedTickSeq);
    }

    [Fact]
    public void Emit_ShouldCountFailedTickAsAttempted_SoTheReceiverSeesTheGap()
    {
        var (emitter, queue, traceEvents, _, buildId, timeProvider) = CreateEmitter();

        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 100, 0, [])));
        emitter.Emit(tickSeq: 1);

        // A tick that fails while being built is lost together with what was drained from the buffer. It is counted as attempted and goes into the previous number of the next tick.
        timeProvider.Fail = true;
        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 101, 0, [])));
        Assert.Throws<InvalidOperationException>(() => emitter.Emit(tickSeq: 2));

        timeProvider.Fail = false;
        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 102, 0, [])));
        emitter.Emit(tickSeq: 3);

        var ticks = queue.DequeueAll().Cast<ObservationTickMessage>().ToList();
        Assert.Equal([1UL, 3UL], ticks.Select(tick => tick.TickSeq));
        Assert.Equal(2UL, ticks[1].PreviousTickSeq);
    }

    /// <summary>The number carried in the Applied Report. Cycles not sent because they had no content are also counted (the point at which the configuration was applied can be compared with the numbers of sent ticks).</summary>
    [Fact]
    public void Emit_ShouldTrackLastIssuedTickSeq_IncludingCyclesWithoutContent()
    {
        var (emitter, queue, traceEvents, _, buildId, _) = CreateEmitter();
        Assert.Equal(0UL, emitter.LastIssuedTickSeq);

        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 100, 0, [])));
        emitter.Emit(tickSeq: 1);
        emitter.Emit(tickSeq: 2);

        Assert.Equal([1UL], queue.DequeueAll().Cast<ObservationTickMessage>().Select(tick => tick.TickSeq));
        Assert.Equal(2UL, emitter.LastIssuedTickSeq);
    }

    /// <summary>A cycle in which the held list changed sends a tick even without trace events. A cycle in which it did not change does not (every tick carries the whole list).</summary>
    [Fact]
    public void Emit_ShouldSendTick_WhenTheStoppedListChanges()
    {
        var (emitter, queue, _, stopped, buildId, _) = CreateEmitter();

        stopped.Add(new StoppedThread(buildId, statementId: 0, threadId: 7, monotonicSince: 1, limitMilliseconds: 500, startSeq: 3, executionNode: null));
        emitter.Emit(tickSeq: 1);
        emitter.Emit(tickSeq: 2);
        stopped.Remove(threadId: 7, startSeq: 3);
        emitter.Emit(tickSeq: 3);

        var ticks = queue.DequeueAll().Cast<ObservationTickMessage>().ToList();
        Assert.Equal([1UL, 3UL], ticks.Select(tick => tick.TickSeq));
        var thread = Assert.Single(ticks[0].StoppedThreads);
        Assert.Equal((0, 7, 500, 3UL), (thread.StatementId, thread.ThreadId, thread.LimitMs, thread.StartSeq));
        Assert.Empty(ticks[1].StoppedThreads);
    }

    /// <summary>Trace events discarded at the limit become, per project, a loss with the count and the first number. The numbers of the remaining trace events have no gaps (what was discarded is the tail).</summary>
    [Fact]
    public void Emit_ShouldReportDroppedEvents_WithTheFirstDroppedSeq()
    {
        var (emitter, queue, traceEvents, _, buildId, _) = CreateEmitter(capacity: 2);

        for (var i = 0; i < 5; i++)
        {
            traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(buildId, 0, 100 + i, 0, [])));
        }

        emitter.Emit(tickSeq: 1);

        var tick = Assert.Single(queue.DequeueAll().Cast<ObservationTickMessage>());
        Assert.Equal([1UL, 2UL], tick.TraceEvents.Select(traceEvent => traceEvent.Seq));
        var loss = Assert.Single(tick.SourceLosses);
        Assert.Equal((SourceLossKind.TraceEvent, 3L, 3UL), (loss.Kind, loss.Count, loss.FirstSeq));
    }

    private static (RuntimeObservationEmitter Emitter, OutboundMessageQueue Queue, TraceEventBuffer TraceEvents, StoppedThreadRegistry Stopped, Guid BuildId, SwitchableTimeProvider TimeProvider) CreateEmitter(
        int capacity = 16)
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceEvents = new TraceEventBuffer(capacity);
        var stopped = new StoppedThreadRegistry();
        // A project without statements carries no Layer 1, so a cycle without trace events has no content and sends no tick.
        var projectState = repository.Register(ProjectRuntimeStateFactory.Create(statementCount: 0));
        var timeProvider = new SwitchableTimeProvider();
        var emitter = new RuntimeObservationEmitter(
            repository,
            traceEvents,
            stopped,
            queue,
            timeProvider,
            InstrumentationLog.Disabled);
        return (emitter, queue, traceEvents, stopped, projectState.BuildId, timeProvider);
    }

    /// <summary>A clock that makes building a tick fail partway (where the time is read).</summary>
    private sealed class SwitchableTimeProvider : TimeProvider
    {
        public bool Fail { get; set; }

        public override DateTimeOffset GetUtcNow()
            => Fail ? throw new InvalidOperationException("Simulated failure while building the tick.") : base.GetUtcNow();
    }
}
