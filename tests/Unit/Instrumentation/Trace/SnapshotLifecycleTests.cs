using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Expressions;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.Trace;

/// <summary>
/// The lifecycle of the Latest Trace Value Snapshot with generations:
/// through removing and re-enabling the Tracepoint and the activation epoch, entries of old generations are not evaluated and are eventually released.
/// </summary>
public sealed class SnapshotLifecycleTests
{
    private static readonly TraceValueExpressionCompiler ExpressionCompiler =
        DebuggeeRuntimeGraphFactory.CreateExpressionCompiler();


    private readonly TraceValueInspectionService _inspectionService = new(new ClrTypeNameResolver());

    [Fact]
    [Trait("Spec", "Spec.Inspect.NoStaleAfterRemoval")]
    public void InspectTraceValue_ShouldReturnCacheMiss_WhenTracepointDisabledAfterCapture()
    {
        var projectState = CreateProjectState();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],CaptureContextToken.None);
        Assert.Equal(TraceValueInspectionStatus.Success, Inspect(projectState).Status);

        // Because removal clears immediately, the stale snapshot is no longer an evaluation target without waiting for the next housekeeping
        projectState.ApplyTracepointSnapshot([0]);

        Assert.Equal(TraceValueInspectionStatus.CacheMiss, Inspect(projectState).Status);
    }

    [Fact]
    [Trait("Spec", "Spec.Inspect.NoStaleAfterRemoval")]
    public void InspectTraceValue_ShouldReturnCacheMissAfterReenable_UntilNextTraceHit()
    {
        var projectState = CreateProjectState();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["old-generation"],CaptureContextToken.None);

        projectState.ApplyTracepointSnapshot([0]);
        projectState.ApplyTracepointSnapshot([0b1000]);

        // After re-enabling, the value of the old generation is not returned, and it is CacheMiss until the next TraceHit
        Assert.Equal(TraceValueInspectionStatus.CacheMiss, Inspect(projectState).Status);

        projectState.CaptureTraceValues(3, ["new-generation"],CaptureContextToken.None);

        var recovered = Inspect(projectState);
        Assert.Equal(TraceValueInspectionStatus.Success, recovered.Status);
        Assert.True(recovered.Result.HasValue);
        Assert.Equal("new-generation", recovered.Result.Value.Summary);
    }

    [Fact]
    public void InspectTraceValue_ShouldKeepSnapshot_WhenUnrelatedStatementObservationConfigurationChanges()
    {
        var projectState = CreateProjectState();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],CaptureContextToken.None);

        // Add statement 5 while statement 3 stays enabled → the epoch is kept and the snapshot stays valid
        projectState.ApplyTracepointSnapshot([0b101000]);

        Assert.Equal(TraceValueInspectionStatus.Success, Inspect(projectState).Status);
    }

    [Fact]
    public void InspectTraceValue_ShouldKeepSnapshot_WhenSameObservationConfigurationReapplied()
    {
        var projectState = CreateProjectState();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],CaptureContextToken.None);

        projectState.ApplyTracepointSnapshot([0b1000]);

        Assert.Equal(TraceValueInspectionStatus.Success, Inspect(projectState).Status);
    }

    /// <summary>Deterministically reproduces the race of a stale entry caused by a late publish.</summary>
    /// <remarks>
    /// Capture A confirms enabled (epoch e1) and stops (captured as staleEntry) → the configuration goes disabled → enabled (epoch e3) →
    /// capture B publishes the entry of e3 → capture A publishes the old entry of e1 late, overwriting it.
    /// Inspect makes it CacheMiss by the epoch mismatch (does not evaluate the wrong generation), and the absence of the overwritten new entry is allowed until the next TraceHit (a temporary CacheMiss).
    /// </remarks>
    [Fact]
    public void InspectTraceValue_ShouldReturnCacheMiss_WhenDelayedCapturePublishesStaleEpochEntry()
    {
        var projectState = CreateProjectState();
        var cache = ProjectRuntimeStateInternals.GetSnapshotCache(projectState);
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["capture-A"],CaptureContextToken.None);
        Assert.True(cache.TryGetEntry(3, out var staleEntry));

        projectState.ApplyTracepointSnapshot([0]);
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["capture-B"],CaptureContextToken.None);
        cache.Publish(3, staleEntry);

        Assert.Equal(TraceValueInspectionStatus.CacheMiss, Inspect(projectState).Status);

        // A stale reference published late after the immediate clear is eventually removed by housekeeping
        projectState.CleanupInvalidSnapshots();
        Assert.False(cache.TryGetEntry(3, out _));

        // It recovers naturally at the next TraceHit
        projectState.CaptureTraceValues(3, ["capture-C"],CaptureContextToken.None);
        var recovered = Inspect(projectState);
        Assert.Equal(TraceValueInspectionStatus.Success, recovered.Status);
        Assert.True(recovered.Result.HasValue);
        Assert.Equal("capture-C", recovered.Result.Value.Summary);
    }

    [Fact]
    public void CleanupInvalidSnapshots_ShouldKeepCurrentEpochEntries()
    {
        var projectState = CreateProjectState();
        projectState.ApplyTracepointSnapshot([0b1000]);
        projectState.CaptureTraceValues(3, ["captured"],CaptureContextToken.None);

        projectState.CleanupInvalidSnapshots();

        Assert.Equal(TraceValueInspectionStatus.Success, Inspect(projectState).Status);
    }

    [Fact]
    public void CaptureTraceValues_ShouldStoreCaptureContextInSnapshotEntry()
    {
        var projectState = CreateProjectState();
        projectState.ApplyTracepointSnapshot([0b1000]);
        var contextHandle = new object();

        projectState.CaptureTraceValues(3, ["captured"],new CaptureContextToken(contextHandle, 0));

        // Confirms that the entry includes the Capture Context, by the same public API path as fixing at acceptance of Inspect
        var input = projectState.CreateInspectionInput(3);
        Assert.True(input.HasEntry);
        Assert.Same(contextHandle, input.Entry!.CaptureContext.Handle);
    }

    private TraceValueInspectionResult Inspect(ProjectRuntimeState projectState)
        => InspectQueryExecutor.Inspect(projectState, 3, "value", ExpressionCompiler, _inspectionService);

    private static ProjectRuntimeState CreateProjectState()
        => ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(string)));
}
