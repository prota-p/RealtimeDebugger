using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Tests.Unit.Instrumentation.Support;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;

namespace RealtimeDebugger.Tests.Unit.Instrumentation.ObservationTick;

/// <remarks>
/// `GC.GetAllocatedBytesForCurrentThread` is a deterministic measurement without environment noise, so unlike the time-based
/// benchmarks (<c>ObservationHotPathBenchmarks</c>; explicit, run manually in Release) this always runs in the normal suite
/// and detects boxing / closures / temporary objects getting into the hot path.
/// For how to run, record, and revise the thresholds, see docs/ja/development/benchmarks.md.
/// </remarks>
public sealed class ObservationAllocationGuardTests
{
    // The size of a node object (64 bit: header 16 + parent 8 + project 8 + entry statement 4 + thread 4 + iteration 8 + loops 8 + number 8 + sent mark 8)
    private const long ExecutionNodeBytes = 72;

    [Fact]
    public void RecordStatementObservation_ShouldNotAllocate_WhenTracepointDisabled()
    {
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(ProjectRuntimeStateFactory.Create(statementCount: 64));
        var runtimeInstance = new GuardProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer());

        // Finish the tier-up of the tiered JIT and static initialization before measuring
        RunObservationLoop(orchestrator, runtimeInstance, iterations: 100_000);

        // Transient runtime bookkeeping such as tier-up and OSR can add a few hundred bytes to the measuring thread,
        // so the minimum of several rounds is judged. A per-op allocation regression of even 1 byte
        // becomes iterations times that (100,000 bytes or more) in every round, so detection power does not drop
        var best = long.MaxValue;
        var enabledCountTotal = 0;
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            enabledCountTotal += RunObservationLoop(orchestrator, runtimeInstance, iterations: 100_000);
            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        }

        // Zero allocation in the steady state is a product requirement for the Layer 1 hot path that every statement passes
        // (also 0 in the measurement of 2026-08-01 to 02). The premise that the Tracepoint is disabled (enabledCount = 0)
        // is checked outside the measured section, so that the Assert itself is not included in the measurement
        Assert.Equal(0, enabledCountTotal);
        Assert.Equal(0, best);
    }

    [Fact]
    public void RecordTraceValues_ShouldStayWithinAllocationBudget_WhenTracepointEnabled()
    {
        var traceHitBuffer = new TraceEventBuffer(capacity: 16);
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new GuardProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        projectState.ApplyTracepointSnapshot([0b1000]);
        object boxedValue = 42;

        const int iterations = 100_000;
        RunCaptureLoop(orchestrator, runtimeInstance, boxedValue, iterations);

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        RunCaptureLoop(orchestrator, runtimeInstance, boxedValue, iterations);
        var bytesPerOp = (GC.GetAllocatedBytesForCurrentThread() - allocatedBefore) / (double)iterations;

        // Basis of the threshold: measured 152 bytes/op (1 variable; object?[1] of the capture expression + 1 entry of LatestTraceValueSnapshot + formatting the TraceHit summary).
        // Exceeding it is treated as an allocation regression on the hot path. To revise the budget, rewrite the basis in this comment and the value in code-transformation.md「計装のコスト」.
        const double budgetBytesPerOp = 160.0;
        Assert.True(bytesPerOp <= budgetBytesPerOp,
            $"Capture path allocated {bytesPerOp:F1} bytes/op (budget: {budgetBytesPerOp:F0} bytes/op).");
    }

    /// <summary>The entry and exit of the method wrapper. Every method call passes through them, so nothing is allocated when no node is made. When one is made (a method with a Tracepoint or a WaitPoint), the allocation is only the one node object (72 bytes).</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void EnterAndExitExecutionNode_ShouldAllocateOnlyTheNodeItMakes(bool methodHasTracepoint, bool methodHasWaitPoint)
    {
        const int iterations = 10_000;
        var map = InstrumentationMapFactory.Map(
            statements: [.. Enumerable.Range(0, 8).Select(_ => InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0))]);
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null));
        var runtimeInstance = new GuardProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer());
        if (methodHasTracepoint)
        {
            projectState.ApplyTracepointSnapshot([0b1000]);
        }

        if (methodHasWaitPoint)
        {
            projectState.ApplyWaitPointSnapshot([new WaitPointRuntimeEntry(3, Timeout.Infinite)]);
        }

        try
        {
            RunExecutionNodeLoop(orchestrator, runtimeInstance, iterations);
            var best = long.MaxValue;
            var enteredTotal = 0;
            for (var round = 0; round < 3; round++)
            {
                var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                enteredTotal += RunExecutionNodeLoop(orchestrator, runtimeInstance, iterations);
                best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            }

            var makesNode = methodHasTracepoint || methodHasWaitPoint;
            Assert.Equal(makesNode ? iterations * 3 : 0, enteredTotal);
            Assert.Equal(makesNode ? iterations * ExecutionNodeBytes : 0, best);
        }
        finally
        {
            ExecutionNodeContext.Current = null;
        }
    }

    /// <summary>The resume of a state machine (the node already exists). It is passed on every resume, so nothing is allocated. No new node is made either.</summary>
    [Fact]
    public void ResumeStateMachineNode_ShouldNotAllocate_AndShouldNotMakeNewNodes()
    {
        const int iterations = 10_000;
        var map = InstrumentationMapFactory.Map(
            statements: [.. Enumerable.Range(0, 8).Select(_ => InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0))]);
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null));
        var runtimeInstance = new GuardProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer());
        projectState.ApplyTracepointSnapshot([0b1000]);

        try
        {
            ExecutionNode? own = null;
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.ExitExecutionNode(orchestrator.EnterExecutionNodeOfStateMachine(ref own, 0, runtimeInstance)!);
            var made = own;
            RunResumeLoop(ref own, runtimeInstance, iterations);
            var best = long.MaxValue;
            var resumedTotal = 0;
            for (var round = 0; round < 3; round++)
            {
                var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                resumedTotal += RunResumeLoop(ref own, runtimeInstance, iterations);
                best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            }

            Assert.Equal(iterations * 3, resumedTotal);
            Assert.Equal(0, best);
            Assert.Same(made, own);
        }
        finally
        {
            ExecutionNodeContext.Current = null;
        }
    }

    /// <summary>The head statement of a loop (a call with a node). It is passed on every iteration, so nothing is allocated (the slots were made on the first pass). An iteration without a hit makes no node.</summary>
    [Fact]
    public void AdvanceLoop_ShouldNotAllocate_AfterTheFirstPass()
    {
        const int iterations = 10_000;
        var map = InstrumentationMapFactory.Map(statements: [InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0)]);
        var node = new ExecutionNode(
            ExecutionNode.Root, new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null), entryStatementId: 0, threadId: 1);

        RunAdvanceLoop(node, iterations);
        var best = long.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            RunAdvanceLoop(node, iterations);
            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        }

        Assert.Equal(0, best);
        // The outer loop counts 4 times, and the inner loop counts again for each outer iteration
        Assert.Equal((iterations * 4L, 2L), (node.Loops![0].Iteration, node.Loops[1].Iteration));
        Assert.All(node.Loops, loop => Assert.Null(loop.Node));
    }

    /// <summary>The shape instrumentation inserts: once at the head statement of the outer loop, twice at the head statement of the inner loop.</summary>
    private static void RunAdvanceLoop(ExecutionNode node, int iterations)
    {
        for (var i = 0; i < iterations; i++)
        {
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.AdvanceLoop(node, slot: 0, loopCount: 2, descendantCount: 1);
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.AdvanceLoop(node, slot: 1, loopCount: 2, descendantCount: 0);
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.SetCurrentLoopAtHead(node, loopId: 1);
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.AdvanceLoop(node, slot: 1, loopCount: 2, descendantCount: 0);
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.SetCurrentLoop(node, loopId: 1);
        }
    }

    private static int RunResumeLoop(ref ExecutionNode? own, ProjectRuntimeInstanceBase runtimeInstance, int iterations)
    {
        var resumed = 0;
        for (var i = 0; i < iterations; i++)
        {
            var token = RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.EnterExecutionNodeOfStateMachine(ref own, 0, runtimeInstance);
            if (token != null)
            {
                resumed++;
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.ExitExecutionNode(token);
            }
        }

        return resumed;
    }

    /// <summary>The same shape as the wrapper instrumentation inserts: looks at the entry mark, and restores at the exit only when a node was made. The return value is the number of times a node was made.</summary>
    private static int RunExecutionNodeLoop(
        RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator orchestrator,
        ProjectRuntimeInstanceBase runtimeInstance,
        int iterations)
    {
        var entered = 0;
        for (var i = 0; i < iterations; i++)
        {
            var token = runtimeInstance.ExecutionNodeEntries!.IsEntry(0)
                ? orchestrator.EnterExecutionNode(0, runtimeInstance)
                : null;
            if (token != null)
            {
                entered++;
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.ExitExecutionNode(token);
            }
        }

        return entered;
    }

    /// <summary>The caller consumes and verifies the return value (the enabled count), to prevent removal by the JIT and to check the premise that the Tracepoint is disabled.</summary>
    private static int RunObservationLoop(
        RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator orchestrator,
        ProjectRuntimeInstanceBase runtimeInstance,
        int iterations)
    {
        var enabledCount = 0;
        for (var i = 0; i < iterations; i++)
        {
            if (orchestrator.RecordStatementObservation(5, runtimeInstance).ShouldCaptureTraceValues)
            {
                enabledCount++;
            }
        }

        return enabledCount;
    }

    private static void RunCaptureLoop(
        RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator orchestrator,
        ProjectRuntimeInstanceBase runtimeInstance,
        object boxedValue,
        int iterations)
    {
        for (var i = 0; i < iterations; i++)
        {
            // Allocating the array literal every time is the same shape as the capture in the probe that ProbeWeaver weaves in
            orchestrator.RecordTraceValues(3, runtimeInstance, [boxedValue]);
        }
    }

    private sealed class GuardProjectRuntimeInstance : ProjectRuntimeInstanceBase
    {
        protected override Type? ResolveStaticType(int staticTypeId) => null;
    }
}
