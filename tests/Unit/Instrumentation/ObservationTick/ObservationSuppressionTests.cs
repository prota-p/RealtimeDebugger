using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <summary>
/// Observation Suppression. Verifies that instrumented code re-entered from observation processing (capture / Inspect)
/// does not pollute Execution Activity, TraceHit, or the Latest Trace Value Snapshot.
/// </summary>
public sealed class ObservationSuppressionTests
{
    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();


    [Fact]
    [Trait("Spec", "Spec.Observation.NoSelfObservation")]
    public void NestedScope_ShouldKeepOuterSuppression_WhenInnerScopeExits()
    {
        Assert.False(ObservationSuppression.IsSuppressed);

        using (ObservationSuppression.Enter())
        {
            Assert.True(ObservationSuppression.IsSuppressed);

            using (ObservationSuppression.Enter())
            {
                Assert.True(ObservationSuppression.IsSuppressed);
            }

            // The end of the inner scope does not lift the outer suppression
            Assert.True(ObservationSuppression.IsSuppressed);
        }

        Assert.False(ObservationSuppression.IsSuppressed);
    }

    [Fact]
    public void EnterAndExit_ShouldNotAllocate()
    {
        // Measure after it has been JIT-compiled
        using (ObservationSuppression.Enter())
        {
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1_000; i++)
        {
            using (ObservationSuppression.Enter())
            {
            }
        }

        var after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(before, after);
    }

    [Fact]
    [Trait("Spec", "Spec.Observation.NoSelfObservation")]
    public void RecordObservation_ShouldBeNoOp_WhileSuppressed()
    {
        var traceHitBuffer = new TraceEventBuffer();
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, traceHitBuffer);
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.ApplyWaitPointSnapshot([new WaitPointRuntimeEntry(3, 250)]);

        using (ObservationSuppression.Enter())
        {
            // While suppressed, not only the capture but also the applied WaitPoint value is not returned (Inspect itself is not held at a WaitPoint inside an instrumented getter)
            var suppressedDecision = orchestrator.RecordStatementObservation(3, runtimeInstance);
            Assert.False(suppressedDecision.ShouldCaptureTraceValues);
            Assert.Equal(0, suppressedDecision.WaitMilliseconds);
            orchestrator.RecordTraceValues(3, runtimeInstance, [new PlainValue { Marker = 1 }]);
        }

        // A record made while suppressed remains in neither Execution Activity, TraceHit, nor the snapshot
        var activity = projectState.CollectExecutionActivitySnapshot();
        Assert.All(activity!, word => Assert.Equal(0, word));
        Assert.Empty(traceHitBuffer.DrainAll().Records);
        Assert.Equal(
            TraceValueInspectionStatus.CacheMiss,
            InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, new TraceValueInspectionService(new ClrTypeNameResolver())).Status);

        // After the suppression is lifted, recording works as usual
        Assert.True(orchestrator.RecordStatementObservation(3, runtimeInstance).ShouldCaptureTraceValues);
    }

    /// <summary>Members (the user's getters) that a Watch Expression with an extent reads on every hit also run inside the suppression.</summary>
    [Fact]
    [Trait("Spec", "Spec.Observation.NoSelfObservation")]
    public void WatchExpressionCopy_ShouldReadMembers_WhileSuppressed()
    {
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("probe", typeof(SuppressionProbe))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, new TraceEventBuffer());
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.ApplyWatchExpressionSnapshot(
            [new WatchExpressionRequest(3, "probe", RealtimeDebugger.Instrumentation.Domain.Models.TraceValues.TraceValueExtent.ForWatch(depth: 1, elements: null, chars: null))],
            ExpressionCompiler,
            DebuggeeRuntimeGraphFactory.CreateInspectionService());
        var probe = new SuppressionProbe();

        orchestrator.RecordTraceValues(3, runtimeInstance, [probe]);

        Assert.Equal([true], probe.SuppressedWhenRead);
        Assert.False(ObservationSuppression.IsSuppressed);
    }

    [Fact]
    public void Capture_ShouldNotRecordObservation_WhenInstrumentedToStringReenters()
    {
        var traceHitBuffer = new TraceEventBuffer();
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, traceHitBuffer);
        // Enable the Tracepoints of both the re-entering statement 3 and the re-entered statement 5
        projectState.ApplyTracepointSnapshot([0b101000]);
        var reentered = false;
        var value = new InstrumentedToStringValue(() =>
        {
            reentered = true;
            // Observation records from an instrumented ToString called during capture are suppressed on every path
            Assert.False(orchestrator.RecordStatementObservation(5, runtimeInstance).ShouldCaptureTraceValues);
            orchestrator.RecordTraceValues(5, runtimeInstance, [123]);
        });

        Assert.True(orchestrator.RecordStatementObservation(3, runtimeInstance).ShouldCaptureTraceValues);
        orchestrator.RecordTraceValues(3, runtimeInstance, [value]);

        Assert.True(reentered);
        var record = Assert.Single(traceHitBuffer.DrainAll().Records);
        Assert.Equal(3, record.StatementId);
        var activity = projectState.CollectExecutionActivitySnapshot();
        // Only the execution of statement 3 remains, and the re-entered statement 5 does not appear in Execution Activity
        Assert.Equal(0b1000, activity![0]);
    }

    [Fact]
    public async Task Inspect_ShouldNotRecordObservationNorOverwriteSnapshot_WhenInstrumentedGetterReenters()
    {
        var traceHitBuffer = new TraceEventBuffer();
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, traceHitBuffer);
        var inspectionService = new TraceValueInspectionService(new ClrTypeNameResolver());
        var sender = new RecordingObservationMessageSender();
        var inspectService = DebuggeeRuntimeGraphFactory.CreateInspectEvaluationService(
            repository, inspectionService, ExpressionCompiler, sender);
        projectState.ApplyTracepointSnapshot([0b101000]);
        var reentered = false;
        var captured = new InstrumentedGetterValue(() =>
        {
            if (reentered)
            {
                return;
            }

            reentered = true;
            // Observation records from an instrumented getter called during Inspect are suppressed on every path
            Assert.False(orchestrator.RecordStatementObservation(5, runtimeInstance).ShouldCaptureTraceValues);
            orchestrator.RecordTraceValues(3, runtimeInstance, [new PlainValue { Marker = 999 }]);
        })
        { Marker = 1 };

        Assert.True(orchestrator.RecordStatementObservation(3, runtimeInstance).ShouldCaptureTraceValues);
        orchestrator.RecordTraceValues(3, runtimeInstance, [captured]);
        traceHitBuffer.DrainAll();
        projectState.CollectExecutionActivitySnapshot();

        // The depth 1 expansion reads the Reentrant getter, and that getter calls back into observation recording
        // (the capture has no Capture Context, so the evaluation runs on the admitted worker thread)
        var request = new InspectRequestMessage
        {
            RequestId = "req-1",
            BuildIdGuid = projectState.BuildId,
            StatementId = 3,
            Expression = "value"
        };
        await inspectService.HandleAsync(request);
        await sender.WaitForInspectResponseAsync(request.RequestId);

        Assert.True(reentered);
        Assert.Empty(traceHitBuffer.DrainAll().Records);
        var activity = projectState.CollectExecutionActivitySnapshot();
        Assert.All(activity!, word => Assert.Equal(0, word));

        // The re-entered RecordTraceValues has not overwritten the Latest Trace Value Snapshot
        // (the static type of "value" is declared as object, so a member expression cannot be used and a child of the depth 1 expansion is checked.
        //   The getter re-entry on re-expansion is made a no-op by the single-shot callback)
        var result = InspectQueryExecutor.Inspect(projectState, 
            3, "value", ExpressionCompiler, inspectionService);
        Assert.Equal(TraceValueInspectionStatus.Success, result.Status);
        Assert.True(result.Result.HasValue);
        var markerChild = result.Result.Value.Children.Single(child => child.Name == "Marker");
        Assert.Equal("1", markerChild.Summary);
    }

    private sealed class PlainValue
    {
        public int Marker { get; set; }
    }

    /// <summary>A value that remembers whether it was inside Observation Suppression when its member was read.</summary>
    public sealed class SuppressionProbe
    {
        private readonly List<bool> _suppressedWhenRead = [];

        public IReadOnlyList<bool> SuppressedWhenRead => _suppressedWhenRead;

        public int Member
        {
            get
            {
                _suppressedWhenRead.Add(ObservationSuppression.IsSuppressed);
                return 1;
            }
        }
    }

    /// <summary>Imitates the ToString of an instrumented user type, and calls back into observation recording from summary formatting.</summary>
    private sealed class InstrumentedToStringValue(Action onToString)
    {
        public override string ToString()
        {
            onToString();
            return "instrumented";
        }
    }

    /// <summary>Imitates a getter of an instrumented user type, and calls back into observation recording from the depth 1 expansion.</summary>
    private sealed class InstrumentedGetterValue(Action onGet)
    {
        public int Marker { get; init; }

        public int Reentrant
        {
            get
            {
                onGet();
                return Marker;
            }
        }
    }
}
