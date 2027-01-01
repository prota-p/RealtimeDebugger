using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.ObservationTick;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>
/// Observations discarded or truncated by an inconsistency between the rewriter and the Map (which happens only from a bug of RTD itself) are not silent; they are counted coarsely as internal in Source Loss.
/// </summary>
public sealed class InternalLossTests
{
    [Fact]
    public void ExecutionOutsideTheMap_ShouldNotMarkAnything_AndBeCountedAsInternalLoss()
    {
        var projectState = ProjectRuntimeStateFactory.Create(statementCount: 4);

        var captures = projectState.RecordStatementExecution(statementId: 4);

        Assert.False(captures);
        Assert.Equal(1, projectState.CollectInternalLossCount());
        // Returns to 0 once collected (the same count is not sent twice).
        Assert.Equal(0, projectState.CollectInternalLossCount());
    }

    [Fact]
    public void ExecutionInsideTheMap_ShouldNotCountInternalLoss()
    {
        var projectState = ProjectRuntimeStateFactory.Create(statementCount: 4);

        projectState.RecordStatementExecution(statementId: 3);

        Assert.Equal(0, projectState.CollectInternalLossCount());
    }

    [Fact]
    public void CaptureWithMoreValuesThanTheMapDeclares_ShouldKeepTheHit_AndCountInternalLoss()
    {
        var projectState = ProjectRuntimeStateFactory.Create(statementCount: 4, statementId: 1, ("a", typeof(int)));
        projectState.ApplyTracepointSnapshot([0b10]);

        var record = projectState.CaptureTraceValues(1, [1, 2], CaptureContextToken.None);

        var variable = Assert.Single(record!.Value.Variables);
        Assert.Equal("a", variable.Name);
        Assert.Equal(1, projectState.CollectInternalLossCount());
    }

    [Fact]
    public void Emit_ShouldCarryInternalLoss_AsSourceLossOfTheProject()
    {
        var queue = new OutboundMessageQueue();
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(ProjectRuntimeStateFactory.Create(statementCount: 4));
        var emitter = new RuntimeObservationEmitter(
            repository,
            new TraceEventBuffer(capacity: 16),
            new StoppedThreadRegistry(),
            queue,
            TimeProvider.System,
            InstrumentationLog.Disabled);

        projectState.RecordStatementExecution(statementId: 9);
        projectState.RecordStatementExecution(statementId: 9);
        emitter.Emit(tickSeq: 5);

        var tick = Assert.IsType<ObservationTickMessage>(Assert.Single(queue.DequeueAll()));
        var loss = Assert.Single(tick.SourceLosses);
        Assert.Equal(SourceLossKind.Internal, loss.Kind);
        Assert.Equal(projectState.BuildId, loss.BuildIdGuid);
        Assert.Equal(2, loss.Count);
        Assert.Equal(1UL, loss.FromTickSeq);
        Assert.Equal(5UL, loss.ToTickSeq);
    }
}
