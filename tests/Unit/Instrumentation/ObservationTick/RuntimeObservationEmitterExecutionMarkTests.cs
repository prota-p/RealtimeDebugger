using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>
/// The promise at tick granularity: a tick that carries a trace event (a hit, the start of a wait) also carries the execution mark of that statement.
/// The executing side writes in the order mark → trace event, so if the collection of the previous tick comes in between, only the mark goes into the previous tick. In that case the sending side fills it in.
/// </summary>
public sealed class RuntimeObservationEmitterExecutionMarkTests
{
    private const int StatementCount = 40;

    [Fact]
    [Trait("Spec", "Spec.Recording.EventTickCarriesExecutionMark")]
    public void Emit_ShouldCarryTheMarkOfAHitStatement_WhenTheMarkWentOutWithThePreviousTick()
    {
        var (emitter, queue, traceEvents, projectState) = CreateEmitter();

        // The order is mark (statement 33) → collection of tick 1 → hit. The mark is in tick 1, and the hit is in tick 2.
        projectState.RecordStatementExecution(33);
        emitter.Emit(tickSeq: 1);
        traceEvents.Append(TraceEventRecord.Hit(new TraceHitRecord(projectState.BuildId, 33, 100, 0, [])));
        emitter.Emit(tickSeq: 2);

        var ticks = queue.DequeueAll().Cast<ObservationTickMessage>().ToList();
        Assert.Equal([33], MarkedStatements(ticks[0]));
        Assert.Empty(ticks[0].TraceEvents);

        // The mark of the same execution is also in the previous tick (a mark being in two ticks is within the promise).
        Assert.Equal([33], MarkedStatements(ticks[1]));
        Assert.Single(ticks[1].TraceEvents);
    }

    [Fact]
    public void Emit_ShouldCarryTheMarkOfAWaitStartStatement_ButNotOfAWaitEnd()
    {
        var (emitter, queue, traceEvents, projectState) = CreateEmitter();

        traceEvents.Append(TraceEventRecord.WaitStart(projectState.BuildId, statementId: 5, threadId: 7, monotonicTimestamp: 100, limitMilliseconds: 250, executionNode: null));
        emitter.Emit(tickSeq: 1);

        // A tick with only the end of a wait adds no mark (the statement ran at the start of the wait).
        traceEvents.Append(TraceEventRecord.WaitEnd(
            projectState.BuildId, statementId: 5, threadId: 7, monotonicTimestamp: 400, WaitEndCause.Elapsed, waitedMilliseconds: 250, limitMilliseconds: 250, executionNode: null));
        emitter.Emit(tickSeq: 2);

        var ticks = queue.DequeueAll().Cast<ObservationTickMessage>().ToList();
        Assert.Equal([5], MarkedStatements(ticks[0]));
        Assert.Empty(MarkedStatements(ticks[1]));
        Assert.Single(ticks[1].TraceEvents);
    }

    /// <summary>Only the statements of trace events are filled in. A tick without trace events carries only the marks set by the executing side.</summary>
    [Fact]
    public void Emit_ShouldNotAddMarks_WhenTheTickHasNoEvents()
    {
        var (emitter, queue, _, projectState) = CreateEmitter();

        projectState.RecordStatementExecution(2);
        emitter.Emit(tickSeq: 1);
        emitter.Emit(tickSeq: 2);

        var ticks = queue.DequeueAll().Cast<ObservationTickMessage>().ToList();
        Assert.Equal([2], MarkedStatements(ticks[0]));
        Assert.All(ticks.Skip(1), tick => Assert.Empty(MarkedStatements(tick)));
    }

    private static int[] MarkedStatements(ObservationTickMessage tick)
        => [.. StatementFlagBuffer.EnumerateSetBits(Assert.Single(tick.ExecutionActivitySnapshots).ExecutedBits, StatementCount)];

    private static (RuntimeObservationEmitter Emitter, OutboundMessageQueue Queue, TraceEventBuffer TraceEvents, ProjectRuntimeState ProjectState) CreateEmitter()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceEvents = new TraceEventBuffer();
        var projectState = repository.Register(ProjectRuntimeStateFactory.Create(StatementCount));
        var emitter = new RuntimeObservationEmitter(
            repository,
            traceEvents,
            new StoppedThreadRegistry(),
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);
        return (emitter, queue, traceEvents, projectState);
    }
}
