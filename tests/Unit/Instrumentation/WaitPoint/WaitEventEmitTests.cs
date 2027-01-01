using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using System.Diagnostics;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.WaitPoint;

/// <summary>The form in which the start and end of a wait are carried in a tick: the number, the wall-clock time (the same conversion as a hit), the limit (finite only), the reason it ended and the time waited, and the Source Loss when the limit is exceeded (kind = traceEvent).</summary>
public sealed class WaitEventEmitTests
{
    [Fact]
    public void Emit_ShouldCarryWaitStartAndEnd_WithLimitReasonWaitedMsAndWallClockTimestamps()
    {
        var (emitter, queue, traceEvents, buildId) = CreateEmitter();

        var before = DateTimeOffset.UtcNow;
        traceEvents.Append(TraceEventRecord.WaitStart(buildId, statementId: 3, threadId: 7, Stopwatch.GetTimestamp(), limitMilliseconds: 250, executionNode: null));
        traceEvents.Append(TraceEventRecord.WaitEnd(buildId, statementId: 3, threadId: 7, Stopwatch.GetTimestamp(), WaitEndCause.Elapsed, waitedMilliseconds: 251, limitMilliseconds: 250, executionNode: null));
        emitter.Emit(tickSeq: 5);
        var after = DateTimeOffset.UtcNow;

        var message = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        Assert.Equal([1UL, 2UL], message.TraceEvents.Select(traceEvent => traceEvent.Seq));
        var (start, end) = (message.TraceEvents[0], message.TraceEvents[1]);
        Assert.Equal(TraceEvent.BodyOneofCase.WaitStart, start.BodyCase);
        Assert.Equal((buildId, 3, 7, 250), (start.BuildIdGuid, start.StatementId, start.ThreadId, start.WaitStart.LimitMs));
        Assert.Equal(TraceEvent.BodyOneofCase.WaitEnd, end.BodyCase);
        Assert.Equal((WaitEndReason.Elapsed, 251, 250), (end.WaitEnd.Reason, end.WaitEnd.WaitedMs, end.WaitEnd.LimitMs));
        foreach (var traceEvent in message.TraceEvents)
        {
            Assert.True(traceEvent.HasTimestampUnixMicros);
            Assert.InRange(DateTimeOffset.UnixEpoch.AddTicks(traceEvent.TimestampUnixMicros * 10), before.AddSeconds(-1), after.AddSeconds(1));
        }

        Assert.Empty(message.SourceLosses);
    }

    /// <summary>Only a finite wait has a limit (expressed by presence). An infinite wait is not given 0 or -1, so that it does not announce "limit 0 ms".</summary>
    [Fact]
    public void Emit_ShouldNotCarryLimitMs_ForAnInfiniteWait()
    {
        var (emitter, queue, traceEvents, buildId) = CreateEmitter();

        traceEvents.Append(TraceEventRecord.WaitStart(buildId, statementId: 3, threadId: 7, Stopwatch.GetTimestamp(), Timeout.Infinite, executionNode: null));
        traceEvents.Append(TraceEventRecord.WaitEnd(buildId, statementId: 3, threadId: 7, Stopwatch.GetTimestamp(), WaitEndCause.Resume, waitedMilliseconds: 40, Timeout.Infinite, executionNode: null));
        emitter.Emit(tickSeq: 5);

        var message = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        Assert.Equal((false, false), (message.TraceEvents[0].WaitStart.HasLimitMs, message.TraceEvents[1].WaitEnd.HasLimitMs));
    }

    [Fact]
    public void Emit_ShouldReportDroppedWaitEvents_AsTraceEventSourceLoss()
    {
        var (emitter, queue, traceEvents, buildId) = CreateEmitter(capacity: 2);

        emitter.Emit(tickSeq: 4);
        queue.DequeueAll();
        for (var i = 0; i < 4; i++)
        {
            traceEvents.Append(TraceEventRecord.WaitStart(buildId, statementId: 3, threadId: i, Stopwatch.GetTimestamp(), limitMilliseconds: 1, executionNode: null));
        }

        emitter.Emit(tickSeq: 7);

        var message = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        Assert.Equal(2, message.TraceEvents.Count);
        var loss = Assert.Single(message.SourceLosses);
        Assert.Equal(
            (SourceLossKind.TraceEvent, buildId, 5ul, 7ul, 2L, 3UL),
            (loss.Kind, loss.BuildIdGuid, loss.FromTickSeq, loss.ToTickSeq, loss.Count, loss.FirstSeq));
    }

    private static (RuntimeObservationEmitter Emitter, OutboundMessageQueue Queue, TraceEventBuffer TraceEvents, Guid BuildId) CreateEmitter(int capacity = TraceEventBuffer.DefaultCapacity)
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceEvents = new TraceEventBuffer(capacity);
        var projectState = repository.Register(ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var emitter = new RuntimeObservationEmitter(
            repository, traceEvents, new StoppedThreadRegistry(), queue, TimeProvider.System, InstrumentationLog.Disabled);
        return (emitter, queue, traceEvents, projectState.BuildId);
    }
}
