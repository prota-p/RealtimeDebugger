using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.WaitPoint;

/// <summary>Verifies holding the WaitPoint configuration (WaitPointRegistry) and the Emit decision (whether to capture + the Wait value to apply). The actual waiting of threads (the release gate) is owned by <see cref="WaitPointGateControllerTests"/>.</summary>
public sealed class WaitPointDecisionTests
{
    [Fact]
    public void Registry_ShouldReturnConfiguredWaits_AndZeroForOthers()
    {
        var registry = new WaitPointRegistry(statementCount: 8);

        registry.ApplySnapshot(
        [
            new WaitPointRuntimeEntry(3, 250),
            new WaitPointRuntimeEntry(5, Timeout.Infinite),
        ]);

        Assert.Equal(250, registry.GetWaitMilliseconds(3));
        Assert.Equal(Timeout.Infinite, registry.GetWaitMilliseconds(5));
        Assert.Equal(0, registry.GetWaitMilliseconds(0));
        Assert.Equal(0, registry.GetWaitMilliseconds(7));
    }

    [Fact]
    public void Registry_ShouldClearAll_WhenSnapshotIsEmpty()
    {
        var registry = new WaitPointRegistry(statementCount: 8);
        registry.ApplySnapshot([new WaitPointRuntimeEntry(3, 250)]);

        registry.ApplySnapshot([]);

        Assert.Equal(0, registry.GetWaitMilliseconds(3));
    }

    [Fact]
    public void Registry_ShouldIgnoreOutOfRangeStatements_Defensively()
    {
        var registry = new WaitPointRegistry(statementCount: 4);

        registry.ApplySnapshot(
        [
            new WaitPointRuntimeEntry(-1, 100),
            new WaitPointRuntimeEntry(4, 100),
            new WaitPointRuntimeEntry(2, 100),
        ]);

        Assert.Equal(100, registry.GetWaitMilliseconds(2));
        Assert.Equal(0, registry.GetWaitMilliseconds(-1));
        Assert.Equal(0, registry.GetWaitMilliseconds(4));
    }

    [Fact]
    public void RecordStatementObservation_ShouldReturnWaitIndependentlyOfTracepoint()
    {
        var repository = new ProjectRuntimeRepository();
        var projectState = repository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new TestProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(repository, new TraceEventBuffer());

        // WaitPoint only (no Tracepoint): no capture needed, with a wait
        projectState.ApplyWaitPointSnapshot([new WaitPointRuntimeEntry(3, 250)]);
        var waitOnly = orchestrator.RecordStatementObservation(3, runtimeInstance);
        Assert.False(waitOnly.ShouldCaptureTraceValues);
        Assert.Equal(250, waitOnly.WaitMilliseconds);

        // Combination of Tracepoint + WaitPoint: both are returned (the ordering contract of capture before Wait is on the generated code side)
        projectState.ApplyTracepointSnapshot([0b1000]);
        var combined = orchestrator.RecordStatementObservation(3, runtimeInstance);
        Assert.True(combined.ShouldCaptureTraceValues);
        Assert.Equal(250, combined.WaitMilliseconds);

        // A statement without a WaitPoint configured: no wait
        var other = orchestrator.RecordStatementObservation(4, runtimeInstance);
        Assert.Equal(0, other.WaitMilliseconds);
    }

    [Fact]
    public void SnapshotConverter_ShouldFoldWireRepresentationIntoSingleWaitValue()
    {
        var snapshot = new ProjectObservationConfigurationSnapshot { BuildIdGuid = Guid.NewGuid() };
        snapshot.WaitPoints.Add(new WaitPointEntry { StatementId = 3, WaitMs = 250, Infinite = false });
        snapshot.WaitPoints.Add(new WaitPointEntry { StatementId = 5, WaitMs = 0, Infinite = true });

        var entries = WaitPointSnapshotConverter.ConvertEntries(snapshot);

        Assert.Collection(
            entries,
            entry =>
            {
                Assert.Equal(3, entry.StatementId);
                Assert.Equal(250, entry.WaitMilliseconds);
            },
            entry =>
            {
                Assert.Equal(5, entry.StatementId);
                Assert.Equal(Timeout.Infinite, entry.WaitMilliseconds);
            });
    }
}
