using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

public sealed class TraceHitCaptureAndEmitTests
{
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000001");

    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();


    [Fact]
    public void RuntimeObservationEmitter_ShouldReportBufferOverflowAsSourceLossWindow()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceHitBuffer = new TraceEventBuffer(capacity: 1);
        var projectState = repository.Register(CreateProjectRuntimeState(statementCount: 8));
        var emitter = new RuntimeObservationEmitter(
            repository,
            traceHitBuffer,
            new StoppedThreadRegistry(),
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);

        // Tick 4 passes without loss, and makes the "previous emit" that is the starting point of the window.
        traceHitBuffer.AppendHit(new TraceHitRecord(projectState.BuildId, 4, 101, 0, []));
        emitter.Emit(tickSeq: 4);
        queue.DequeueAll();

        // 4 hits arrive before the next emit, and since the capacity is 1, 3 overflow.
        traceHitBuffer.AppendHit(new TraceHitRecord(projectState.BuildId, 4, 101, 0, []));
        traceHitBuffer.AppendHit(new TraceHitRecord(projectState.BuildId, 5, 102, 0, []));
        traceHitBuffer.AppendHit(new TraceHitRecord(projectState.BuildId, 6, 103, 0, []));
        traceHitBuffer.AppendHit(new TraceHitRecord(projectState.BuildId, 7, 104, 0, []));
        emitter.Emit(tickSeq: 7);

        var observationTick = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        var sourceLoss = Assert.Single(observationTick.SourceLosses);
        Assert.Equal(projectState.BuildId, sourceLoss.BuildIdGuid);
        Assert.Equal(SourceLossKind.TraceEvent, sourceLoss.Kind);
        Assert.Equal(3, sourceLoss.Count);

        // The window is "the Tick after the previous emit to the current Tick". The lost range is not mistaken even when the drain interval is long.
        Assert.Equal<ulong>(5, sourceLoss.FromTickSeq);
        Assert.Equal<ulong>(7, sourceLoss.ToTickSeq);
    }

    [Fact]
    public void RuntimeObservationEmitter_ShouldAttributeSourceLossToEachProject()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceHitBuffer = new TraceEventBuffer(capacity: 1);
        var first = repository.Register(CreateProjectRuntimeState(statementCount: 8));
        var second = repository.Register(CreateProjectRuntimeState(statementCount: 8));
        var emitter = new RuntimeObservationEmitter(
            repository,
            traceHitBuffer,
            new StoppedThreadRegistry(),
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);

        // The first hit fills the buffer, and the rest are counted per project (first: 1 / second: 2).
        traceHitBuffer.AppendHit(new TraceHitRecord(first.BuildId, 4, 101, 0, []));
        traceHitBuffer.AppendHit(new TraceHitRecord(first.BuildId, 5, 102, 0, []));
        traceHitBuffer.AppendHit(new TraceHitRecord(second.BuildId, 6, 103, 0, []));
        traceHitBuffer.AppendHit(new TraceHitRecord(second.BuildId, 7, 104, 0, []));
        emitter.Emit(tickSeq: 3);

        var observationTick = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));

        // With a total per process, the debugger side could not choose the output destination (a file per Project).
        Assert.Equal(2, observationTick.SourceLosses.Count);
        Assert.Equal(1, Assert.Single(observationTick.SourceLosses, loss => loss.BuildIdGuid == first.BuildId).Count);
        Assert.Equal(2, Assert.Single(observationTick.SourceLosses, loss => loss.BuildIdGuid == second.BuildId).Count);
    }

    /// <summary>
    /// The receiving side closes the whole connection when one message exceeds the limit (16 MB). A tick that exceeds the limit because of trace events has its last trace events removed to fit the limit,
    /// and the number removed is carried in the Source Loss of the same tick (a legitimate debuggee is not disconnected).
    /// </summary>
    [Fact]
    [Trait("Threat", "debuggee-message-robustness")]
    public void RuntimeObservationEmitter_ShouldDropTraceHitsAndReportSourceLoss_WhenTheTickExceedsTheMessageLimit()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceHitBuffer = new TraceEventBuffer();
        var projectState = repository.Register(CreateProjectRuntimeState(statementCount: 8));
        projectState.RecordStatementExecution(2);
        var emitter = new RuntimeObservationEmitter(
            repository,
            traceHitBuffer,
            new StoppedThreadRegistry(),
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);

        // 20 values of 1 MB each (20 MB in total). The summary of a value is cut at 256 characters, but one message can exceed the limit by the number of children and of hits.
        const int HitCount = 20;
        var large = new string('x', 1024 * 1024);
        for (var i = 0; i < HitCount; i++)
        {
            traceHitBuffer.AppendHit(new TraceHitRecord(
                projectState.BuildId, i % 8, 101, 0, [new TraceValueNode("value", "System.String", large, TraceValueKind.String)]));
        }

        emitter.Emit(tickSeq: 7);

        var observationTick = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        var encoded = new RealtimeDebugger.Protocol.Transport.ProtobufEnvelopeCodec().Encode(observationTick);
        Assert.InRange(encoded.Length, 1, RealtimeDebugger.Protocol.Transport.WebSocketMessageBroker.MaxMessageBytes);

        // Hits that happened first are kept, and the tail is removed. The number removed plus the number kept is the original number. The loss carries the number at which removal started.
        var sourceLoss = Assert.Single(observationTick.SourceLosses);
        Assert.Equal(projectState.BuildId, sourceLoss.BuildIdGuid);
        Assert.Equal(SourceLossKind.TraceEvent, sourceLoss.Kind);
        Assert.InRange(observationTick.TraceEvents.Count, 1, HitCount - 1);
        Assert.Equal(HitCount, observationTick.TraceEvents.Count + sourceLoss.Count);
        Assert.Equal(observationTick.TraceEvents[^1].Seq + 1, sourceLoss.FirstSeq);
        Assert.Equal(Enumerable.Range(0, observationTick.TraceEvents.Count).Select(i => i % 8), observationTick.TraceEvents.Select(hit => hit.StatementId));
        Assert.Equal<ulong>(7, sourceLoss.ToTickSeq);

        // Execution Activity is not removed.
        Assert.Single(observationTick.ExecutionActivitySnapshots);
    }

    /// <summary>If the same project already has a loss from buffer overflow, the number removed for size is added to that row (one row per project × kind). A tick that fits the limit is not touched.</summary>
    [Fact]
    [Trait("Threat", "debuggee-message-robustness")]
    public void ObservationTickSizeLimiter_ShouldMergeIntoTheExistingSourceLoss_AndLeaveFittingTicksUntouched()
    {
        var other = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000002");
        var message = new ObservationTickMessage { TickSeq = 9 };
        for (var i = 0; i < 4; i++)
        {
            var traceEvent = new TraceEvent { Seq = (ulong)(i + 1), BuildIdGuid = i < 2 ? BuildId : other, StatementId = i, Hit = new TraceHitBody() };
            traceEvent.Hit.Locals.Add(new VariableNode { Name = "value", Summary = new string('x', 1000) });
            message.TraceEvents.Add(traceEvent);
        }

        message.SourceLosses.Add(new SourceLoss { BuildIdGuid = other, Kind = SourceLossKind.TraceEvent, FromTickSeq = 8, ToTickSeq = 9, Count = 5 });

        Assert.Equal(0, ObservationTickSizeLimiter.TrimTraceEvents(message, ObservationTickSizeLimiter.Measure(message), maxBytes: 1_000_000, 8, 9));
        Assert.Equal(4, message.TraceEvents.Count);

        // The limit of 2,500 bytes fits only 2 events (a little over 1,000 bytes each). The last 2 (the project of other) are removed.
        Assert.Equal(2, ObservationTickSizeLimiter.TrimTraceEvents(message, ObservationTickSizeLimiter.Measure(message), maxBytes: 2_500, 8, 9));

        Assert.Equal([0, 1], message.TraceEvents.Select(hit => hit.StatementId));
        Assert.InRange(message.CalculateSize(), 1, 2_500);
        var sourceLoss = Assert.Single(message.SourceLosses);
        Assert.Equal(other, sourceLoss.BuildIdGuid);
        Assert.Equal(7, sourceLoss.Count);
    }

    [Fact]
    public void RuntimeObservationEmitter_ShouldSendExecutionActivityAndTraceHitsInOneObservationTick()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var traceHitBuffer = new TraceEventBuffer();
        var projectState = repository.Register(CreateProjectRuntimeState(statementCount: 8));
        projectState.RecordStatementExecution(2);
        traceHitBuffer.AppendHit(new TraceHitRecord(
            projectState.BuildId,
            4,
            101,
            0,
            [new TraceValueNode("count", "System.Int32", "42", TraceValueKind.Primitive)]));
        traceHitBuffer.AppendHit(new TraceHitRecord(projectState.BuildId, 5, 102, 0, []));
        var emitter = new RuntimeObservationEmitter(
            repository,
            traceHitBuffer,
            new StoppedThreadRegistry(),
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);

        emitter.Emit(tickSeq: 7);

        var message = Assert.Single(queue.DequeueAll());
        var observationTick = Assert.IsType<ObservationTickMessage>(message);
        Assert.Equal<ulong>(7, observationTick.TickSeq);
        var executionActivity = Assert.Single(observationTick.ExecutionActivitySnapshots);
        // In addition to the mark set by the executing side (statement 2), the marks of the hit statements (4, 5) are also carried in the same tick.
        Assert.Equal(0b11_0100, Assert.Single(executionActivity.ExecutedBits));
        Assert.Collection(observationTick.TraceEvents,
            traceHit =>
            {
                Assert.Equal(projectState.BuildId, traceHit.BuildIdGuid);
                Assert.Equal(4, traceHit.StatementId);
                Assert.Equal(101, traceHit.ThreadId);
                var variable = Assert.Single(traceHit.Hit.Locals);
                Assert.Equal("count", variable.Name);
                Assert.Equal("System.Int32", variable.TypeName);
                Assert.Equal("42", variable.Summary);
                Assert.Equal(RealtimeDebugger.Protocol.Messages.VariableKind.Primitive, variable.Kind);
                Assert.Empty(variable.Children);
            },
            traceHit =>
            {
                Assert.Equal(projectState.BuildId, traceHit.BuildIdGuid);
                Assert.Equal(5, traceHit.StatementId);
                Assert.Equal(102, traceHit.ThreadId);
                Assert.Empty(traceHit.Hit.Locals);
            });
    }

    [Fact]
    public void Trace_ShouldAppendTraceHitOnlyWhenTracepointIsEnabled()
    {
        var traceHitBuffer = new TraceEventBuffer();
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        projectState.ProjectInstrumentationMap.StatementMappings[3].Locals.AddRange(
            [InstrumentationMapFactory.Local("count"), InstrumentationMapFactory.Local("message"), InstrumentationMapFactory.Local("missing")]);

        projectState.ApplyTracepointSnapshot([0b1000]);
        var enabledResult = orchestrator.RecordStatementObservation(3, runtimeInstance);
        if (enabledResult.ShouldCaptureTraceValues)
        {
            orchestrator.RecordTraceValues(3, runtimeInstance, [42, "hello"]);
        }

        projectState.ApplyTracepointSnapshot([0]);
        var disabledResult = orchestrator.RecordStatementObservation(3, runtimeInstance);
        orchestrator.RecordTraceValues(3, runtimeInstance, [100, "disabled"]);

        var records = traceHitBuffer.DrainAll().Records;
        var record = Assert.Single(records);
        Assert.True(enabledResult.ShouldCaptureTraceValues);
        Assert.False(disabledResult.ShouldCaptureTraceValues);
        Assert.Equal(projectState.BuildId, record.BuildId);
        Assert.Equal(3, record.StatementId);
        Assert.True(record.ThreadId > 0);
        Assert.Collection(record.Variables,
            variable =>
            {
                Assert.Equal("count", variable.Name);
                Assert.Equal("System.Int32", variable.TypeName);
                Assert.Equal("42", variable.Summary);
                Assert.Equal(TraceValueKind.Primitive, variable.Kind);
            },
            variable =>
            {
                Assert.Equal("message", variable.Name);
                Assert.Equal("System.String", variable.TypeName);
                Assert.Equal("hello", variable.Summary);
                Assert.Equal(TraceValueKind.String, variable.Kind);
            });
    }

    [Fact]
    public void Trace_ShouldUpdateLatestTraceValueSnapshotOnlyWhenTracepointIsEnabled()
    {
        var traceHitBuffer = new TraceEventBuffer();
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8, statementId: 3, ["value"]));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());
        var disabledValue = new InspectableValue { Marker = 1 };
        var enabledValue = new InspectableValue { Marker = 2 };

        projectState.ApplyTracepointSnapshot([0]);
        orchestrator.RecordTraceValues(3, runtimeInstance, [disabledValue]);

        Assert.Equal(
            TraceValueInspectionStatus.CacheMiss,
            InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, inspectionService).Status);

        projectState.ApplyTracepointSnapshot([0b1000]);
        orchestrator.RecordTraceValues(3, runtimeInstance, [enabledValue]);

        var result = InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, inspectionService);
        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        var child = Assert.Single(result.Result.Value.Children);
        Assert.Equal("Marker", child.Name);
        Assert.Equal("2", child.Summary);
    }

    [Fact]
    public void Trace_ShouldReturnStringValueWithoutChildren_WhenLatestCaptureIsNotAnObject()
    {
        // The Latest Trace Value Snapshot holds the whole Locals (including null, string, and value types),
        // so even if a variable that was an inspectable object until just before is overwritten with a non-object value, it is not a cache miss.
        var traceHitBuffer = new TraceEventBuffer();
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8, statementId: 3, ["value"]));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());
        projectState.ApplyTracepointSnapshot([0b1000]);

        orchestrator.RecordTraceValues(3, runtimeInstance, [new InspectableValue()]);
        Assert.Equal(
            TraceValueInspectionStatus.Success,
            InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, inspectionService).Status);

        orchestrator.RecordTraceValues(3, runtimeInstance, ["not an object"]);

        var result = InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, inspectionService);
        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        Assert.Equal(TraceValueKind.String, result.Result.Value.Kind);
        Assert.Equal("not an object", result.Result.Value.Summary);
        Assert.Empty(result.Result.Value.Children);
        var records = traceHitBuffer.DrainAll().Records;
        Assert.Equal(2, records.Count);
        Assert.Equal(TraceValueKind.String, Assert.Single(records[1].Variables).Kind);
    }

    [Fact]
    public void Trace_ShouldReturnNullValueSuccess_NotCacheMiss_WhenLatestCaptureIsNull()
    {
        // A value in the snapshot being null is distinguished from the statement not having been hit (cache miss).
        var traceHitBuffer = new TraceEventBuffer();
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8, statementId: 3, ["value"]));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());
        projectState.ApplyTracepointSnapshot([0b1000]);

        orchestrator.RecordTraceValues(3, runtimeInstance, [null]);

        var result = InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, inspectionService);
        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        Assert.Equal(TraceValueKind.Null, result.Result.Value.Kind);
        Assert.Empty(result.Result.Value.Children);
    }

    [Fact]
    public void Trace_ShouldContinue_WhenVariableToStringThrows()
    {
        var traceHitBuffer = new TraceEventBuffer();
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(CreateProjectRuntimeState(statementCount: 8));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        projectState.ProjectInstrumentationMap.StatementMappings[3].Locals.Add(InstrumentationMapFactory.Local("value"));

        projectState.ApplyTracepointSnapshot([0b1000]);
        orchestrator.RecordTraceValues(3, runtimeInstance, [new ThrowingToStringValue()]);

        var record = Assert.Single(traceHitBuffer.DrainAll().Records);
        var variable = Assert.Single(record.Variables);
        Assert.Equal("value", variable.Name);
        Assert.Equal(TraceValueKind.Object, variable.Kind);
        Assert.Contains("ToString() threw", variable.Summary);
    }

    private static ProjectRuntimeState CreateProjectRuntimeState(int statementCount)
        => ProjectRuntimeStateFactory.Create(statementCount);

    // "value" is shared by tests that capture several types (object/string/null),
    // so StaticTypeName is fixed to object, imitating a variable actually declared as object.
    private static ProjectRuntimeState CreateProjectRuntimeState(int statementCount, int statementId, string[] variableNames)
        => ProjectRuntimeStateFactory.Create(
            statementCount,
            statementId,
            variableNames.Select(name => (name, typeof(object))).ToArray());

    private sealed class InspectableValue
    {
        public int Marker { get; set; }
    }

    private sealed class ThrowingToStringValue
    {
        public override string ToString()
        {
            throw new InvalidOperationException("Cannot format value.");
        }
    }
}
