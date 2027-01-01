using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Infrastructure.Execution;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using System.Diagnostics;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;

namespace RealtimeDebugger.Tests.Benchmarks.Instrumentation;

/// <summary>
/// A simple measurement of the observation hot path: measures the processing time and allocation of RecordStatementObservation, which every instrumented statement goes through, and of the capture path (RecordTraceValues) with a Tracepoint enabled.
/// </summary>
/// <remarks>
/// <para>
/// The steps to run it and the rules for order-of-magnitude guards and remeasuring are in docs/ja/development/benchmarks.md. It is explicit to keep it out of normal test runs.
/// </para>
/// <para>
/// It is a **manual imitation** of the probe the IL engine (`ProbeWeaver.BuildProbe`) inserts. For a change that alters the shape of the probe, first make this loop follow the new shape, then measure.
/// </para>
/// <para>
/// It calls the orchestrator directly without going through the facade (`InstrumentationFacade.Emit`): the lazy initialization of the facade starts the whole runtime including the WebSocket channel and pollutes the measurement (the difference is one read of a static field).
/// </para>
/// </remarks>
public sealed class ObservationHotPathBenchmarks
{
    private const string ResultFileName = "rtdg-observation-benchmarks.txt";
    private const int Iterations = 1_000_000;

    [Fact(Explicit = true)]
    public void CapturePath_ShouldStayWithinTimeAndAllocationGuard()
    {
        var traceHitBuffer = new TraceEventBuffer(capacity: 16);
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(
            ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("value", typeof(object))));
        var runtimeInstance = new BenchmarkProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, traceHitBuffer);
        projectState.ApplyTracepointSnapshot([0b1000]);
        object boxedValue = 42;

        RunLoop(orchestrator, runtimeInstance, boxedValue, 100_000);
        RunBaselineLoop(Iterations);

        var bestNsPerOp = double.MaxValue;
        var bytesPerOp = 0.0;
        var baselineBestNsPerOp = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var elapsed = RunLoop(orchestrator, runtimeInstance, boxedValue, Iterations);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            var nsPerOp = elapsed.TotalMilliseconds * 1_000_000.0 / Iterations;
            if (nsPerOp < bestNsPerOp)
            {
                bestNsPerOp = nsPerOp;
                bytesPerOp = (double)allocated / Iterations;
            }

            baselineBestNsPerOp = Math.Min(
                baselineBestNsPerOp,
                RunBaselineLoop(Iterations).TotalMilliseconds * 1_000_000.0 / Iterations);
        }

        WriteResult(
            $"RecordTraceValues capture path: best {bestNsPerOp:F1} ns/op, {bytesPerOp:F1} bytes/op, " +
            $"baseline {baselineBestNsPerOp:F3} ns/op, overhead {bestNsPerOp - baselineBestNsPerOp:F1} ns/op " +
            $"({Iterations:N0} iterations x3)");

#if !DEBUG
        // Order-of-magnitude guard: about 10 times the measured 78.9 to 89.6 ns/op (2026-08-02, Release).
        // Detects only regressions on the level of a lock / synchronous I/O / massive allocation slipping in (does not aim at slight degradation)
        Assert.True(bestNsPerOp < 800.0,
            $"Capture path took {bestNsPerOp:F1} ns/op (guard: 800 ns/op). Hot path regression suspected.");
#endif
    }

    /// <summary>A simple measurement of RecordStatementObservation (the path with Tracepoints disabled), which every instrumented statement goes through. For watching regressions in the suppression check and in reading immutable state.</summary>
    [Fact(Explicit = true)]
    public void RecordStatementObservation_ShouldStayWithinTimeGuard()
    {
        const long hotLoopIterations = 200_000_000;
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(ProjectRuntimeStateFactory.Create(statementCount: 64));
        var runtimeInstance = new BenchmarkProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer());

        RunObservationLoop(orchestrator, runtimeInstance, 10_000_000);
        RunBaselineLoop(10_000_000);

        var best = double.MaxValue;
        var baselineBest = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var elapsed = RunObservationLoop(orchestrator, runtimeInstance, hotLoopIterations);
            best = Math.Min(best, elapsed.TotalMilliseconds * 1_000_000.0 / hotLoopIterations);

            baselineBest = Math.Min(
                baselineBest,
                RunBaselineLoop(hotLoopIterations).TotalMilliseconds * 1_000_000.0 / hotLoopIterations);
        }

        WriteResult(
            $"RecordStatementObservation hot loop: best {best:F3} ns/op, " +
            $"baseline {baselineBest:F3} ns/op, overhead {best - baselineBest:F3} ns/op " +
            $"({hotLoopIterations:N0} iterations x3)");

#if !DEBUG
        // Order-of-magnitude guard: about 10 times the measured 10.57 to 10.63 ns/op (2026-08-01 to 02, Release).
        // Detects regressions on the level of a lock / allocation slipping in, because this is the most important path, which every statement goes through
        Assert.True(best < 100.0,
            $"Layer 1 hot loop took {best:F3} ns/op (guard: 100 ns/op). Hot path regression suspected.");
#endif
    }

    /// <summary>
    /// A simple measurement of the method wrapper (the entry and exit of an Execution Node): passing straight through a method without Tracepoints, making a node and restoring (allocates one node object), and
    /// 4 threads making nodes at the same time (there is no shared state, so they contend only for allocation).
    /// </summary>
    [Fact(Explicit = true)]
    public void ExecutionNodeWrap_ShouldStayWithinTimeGuard()
    {
        const long passThroughIterations = 200_000_000;
        const int nodeIterations = 1_000_000;
        var map = InstrumentationMapFactory.Map(
            statements: [.. Enumerable.Range(0, 8).Select(_ => InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0))]);
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null));
        var runtimeInstance = new BenchmarkProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var recording = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer());

        // Without a Tracepoint: passes straight through
        RunExecutionNodeLoop(recording, runtimeInstance, 10_000_000);
        var passThrough = double.MaxValue;
        var baseline = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            passThrough = Math.Min(passThrough, RunExecutionNodeLoop(recording, runtimeInstance, passThroughIterations).TotalMilliseconds * 1_000_000.0 / passThroughIterations);
            baseline = Math.Min(baseline, RunBaselineLoop(passThroughIterations).TotalMilliseconds * 1_000_000.0 / passThroughIterations);
        }

        // With a Tracepoint: makes a node and restores
        projectState.ApplyTracepointSnapshot([0b1000]);
        RunExecutionNodeLoop(recording, runtimeInstance, 100_000);
        var recorded = double.MaxValue;
        var contended = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            recorded = Math.Min(recorded, RunExecutionNodeLoop(recording, runtimeInstance, nodeIterations).TotalMilliseconds * 1_000_000.0 / nodeIterations);

            const int threads = 4;
            var stopwatch = Stopwatch.StartNew();
            Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ => RunExecutionNodeLoop(recording, runtimeInstance, nodeIterations));
            stopwatch.Stop();
            // The wall time of one entry and exit as seen from one thread
            contended = Math.Min(contended, stopwatch.Elapsed.TotalMilliseconds * 1_000_000.0 / nodeIterations);
        }

        // State machines: passing straight through without a Tracepoint, and a resume after having a node (only swaps the current node and restores it)
        ExecutionNode? own = null;
        RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.ExitExecutionNode(recording.EnterExecutionNodeOfStateMachine(ref own, 0, runtimeInstance)!);
        RunStateMachineLoop(ref own, runtimeInstance, 10_000_000);
        var resume = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            resume = Math.Min(resume, RunStateMachineLoop(ref own, runtimeInstance, passThroughIterations).TotalMilliseconds * 1_000_000.0 / passThroughIterations);
        }

        projectState.ApplyTracepointSnapshot([0]);
        ExecutionNode? none = null;
        var stateMachinePassThrough = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            stateMachinePassThrough = Math.Min(stateMachinePassThrough, RunStateMachineLoop(ref none, runtimeInstance, passThroughIterations).TotalMilliseconds * 1_000_000.0 / passThroughIterations);
        }

        ExecutionNodeContext.Current = null;

        WriteResult(
            $"ExecutionNode wrap: pass-through {passThrough:F3} ns/op (baseline {baseline:F3}), " +
            $"enter+exit {recorded:F1} ns/op, 4 threads {contended:F1} ns/op per call, " +
            $"state machine pass-through {stateMachinePassThrough:F3} ns/op, resume {resume:F3} ns/op");

#if !DEBUG
        // Order-of-magnitude guard: about 10 times the measured value (2026-12-04, Release, VM). Every method call goes through the pass-through
        Assert.True(passThrough < 20.0, $"Execution node pass-through took {passThrough:F3} ns/op (guard: 20 ns/op).");
        Assert.True(recorded < 500.0, $"Execution node enter+exit took {recorded:F1} ns/op (guard: 500 ns/op).");
        Assert.True(stateMachinePassThrough < 20.0, $"State machine pass-through took {stateMachinePassThrough:F3} ns/op (guard: 20 ns/op).");
        Assert.True(resume < 20.0, $"State machine resume took {resume:F3} ns/op (guard: 20 ns/op).");
#endif
    }

    /// <summary>
    /// A simple measurement of the instrumentation of loop iterations: the prelude of statements in methods with loops (without a node = only the check of a local; with a node = advances the iteration at the head and writes the current loop), and
    /// a hit that makes an iteration node (each time the head is passed, the first hit of that iteration allocates one node).
    /// </summary>
    /// <remarks>One iteration is one head statement and one body statement (a manual imitation of the shape `ProbeWeaver.BuildLoopTracking` inserts). The values are per iteration.</remarks>
    [Fact(Explicit = true)]
    public void LoopTracking_ShouldStayWithinTimeGuard()
    {
        const long iterations = 200_000_000;
        const int nodeIterations = 1_000_000;
        var map = InstrumentationMapFactory.Map(
            statements:
            [
                InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0),
                InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0, loopId: 0),
                InstrumentationMapFactory.Statement(executionNodeEntryStatementId: 0, loopId: 0),
            ],
            loops: [InstrumentationMapFactory.Loop(1)]);
        var projectState = new ProjectRuntimeState(map, ProjectRuntimeStateFactory.EmbeddedBuildOf(map), _ => null);
        var node = new ExecutionNode(ExecutionNode.Root, projectState, entryStatementId: 0, threadId: 1);

        RunLoopTrackingLoop(node, 10_000_000);
        RunLoopTrackingLoop(null, 10_000_000);
        var (withoutNode, withNode, baseline) = (double.MaxValue, double.MaxValue, double.MaxValue);
        for (var round = 0; round < 3; round++)
        {
            withoutNode = Math.Min(withoutNode, RunLoopTrackingLoop(null, iterations).TotalMilliseconds * 1_000_000.0 / iterations);
            withNode = Math.Min(withNode, RunLoopTrackingLoop(node, iterations).TotalMilliseconds * 1_000_000.0 / iterations);
            baseline = Math.Min(baseline, RunLoopBodyBaseline(iterations).TotalMilliseconds * 1_000_000.0 / iterations);
        }

        RunIterationNodeLoop(projectState, node, 100_000);
        var iterationNode = double.MaxValue;
        var bytesPerIteration = 0.0;
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var elapsed = RunIterationNodeLoop(projectState, node, nodeIterations).TotalMilliseconds * 1_000_000.0 / nodeIterations;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            if (elapsed < iterationNode)
            {
                iterationNode = elapsed;
                bytesPerIteration = (double)allocated / nodeIterations;
            }
        }

        WriteResult(
            $"Loop tracking (per iteration = head + 1 body statement): baseline {baseline:F3} ns, without node {withoutNode:F3} ns, with node {withNode:F3} ns, " +
            $"iteration node on hit {iterationNode:F1} ns・{bytesPerIteration:F1} bytes");

#if !DEBUG
        // Order-of-magnitude guard: about 10 times the measured value (2026-12-05, Release, VM). Every statement of every method with loops goes through the case without a node
        Assert.True(withoutNode < 20.0, $"Loop tracking without a node took {withoutNode:F3} ns per iteration (guard: 20 ns).");
        Assert.True(withNode < 50.0, $"Loop tracking with a node took {withNode:F3} ns per iteration (guard: 50 ns).");
        Assert.True(iterationNode < 500.0, $"Making an iteration node took {iterationNode:F1} ns (guard: 500 ns).");
#endif
    }

    /// <summary>The shape the instrumentation inserts before statements of a loop: if it has its own node, it advances the iteration at the head statement and writes the current loop at each statement. Without a node, only the check.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static TimeSpan RunLoopTrackingLoop(ExecutionNode? own, long iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        long survived = 0;
        for (long i = 0; i < iterations; i++)
        {
            if (own != null)
            {
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.AdvanceLoop(own, slot: 0, loopCount: 1, descendantCount: 0);
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.SetCurrentLoopAtHead(own, loopId: 0);
            }

            survived += i & 1;
            if (own != null)
            {
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.SetCurrentLoop(own, loopId: 0);
            }

            survived += i & 2;
        }

        stopwatch.Stop();
        Assert.True(survived >= 0);
        return stopwatch.Elapsed;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static TimeSpan RunLoopBodyBaseline(long iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        long survived = 0;
        for (long i = 0; i < iterations; i++)
        {
            survived += i & 1;
            survived += i & 2;
        }

        stopwatch.Stop();
        Assert.True(survived >= 0);
        return stopwatch.Elapsed;
    }

    /// <summary>A loop that hits at every iteration: advances the iteration at the head, and looks up the node the hit of the body statement points at (the node of that iteration). Makes one node per iteration.</summary>
    private static TimeSpan RunIterationNodeLoop(ProjectRuntimeState projectState, ExecutionNode own, int iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        long made = 0;
        for (var i = 0; i < iterations; i++)
        {
            RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.AdvanceLoop(own, slot: 0, loopCount: 1, descendantCount: 0);
            made += projectState.ResolveHitNode(2, own)!.Iteration;
        }

        stopwatch.Stop();
        Assert.True(made > 0);
        return stopwatch.Elapsed;
    }

    /// <summary>The same shape as the wrapper the instrumentation inserts into MoveNext of a state machine (the entry is the facade; if there is a node, it is swapped in and restored at the exit).</summary>
    private static TimeSpan RunStateMachineLoop(ref ExecutionNode? own, ProjectRuntimeInstanceBase runtimeInstance, long iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        long survived = 0;
        for (long i = 0; i < iterations; i++)
        {
            var token = RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.EnterExecutionNodeOfStateMachine(ref own, 0, runtimeInstance);
            survived += i & 1;
            if (token != null)
            {
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.ExitExecutionNode(token);
            }
        }

        stopwatch.Stop();
        Assert.True(survived >= 0);
        return stopwatch.Elapsed;
    }

    /// <summary>The same shape as the wrapper the instrumentation inserts: checks the entry mark, and restores at the exit only when a node was made.</summary>
    private static TimeSpan RunExecutionNodeLoop(
        RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator orchestrator,
        ProjectRuntimeInstanceBase runtimeInstance,
        long iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        long survived = 0;
        for (long i = 0; i < iterations; i++)
        {
            var token = runtimeInstance.ExecutionNodeEntries!.IsEntry(0)
                ? orchestrator.EnterExecutionNode(0, runtimeInstance)
                : null;
            survived += i & 1;
            if (token != null)
            {
                RealtimeDebugger.Instrumentation.Public.InstrumentationFacade.ExitExecutionNode(token);
            }
        }

        stopwatch.Stop();
        Assert.True(survived >= 0);
        return stopwatch.Elapsed;
    }

    private static TimeSpan RunObservationLoop(
        RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator orchestrator,
        ProjectRuntimeInstanceBase runtimeInstance,
        long iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        var enabledCount = 0;
        for (long i = 0; i < iterations; i++)
        {
            // An imitation of the same shape as the generated code: receives the decision, then the capture branch + the WaitPoint branch
            // (ApplyWaitPoint of the facade returns at once for a Wait value of 0, so that fast path branch is reproduced inline)
            var decision = orchestrator.RecordStatementObservation(5, runtimeInstance);
            if (decision.ShouldCaptureTraceValues)
            {
                enabledCount++;
            }

            if (decision.WaitMilliseconds != 0)
            {
                orchestrator.ApplyWaitPoint(5, runtimeInstance);
            }
        }

        stopwatch.Stop();
        Assert.Equal(0, enabledCount);
        return stopwatch.Elapsed;
    }

    private static TimeSpan RunLoop(
        RealtimeDebugger.Instrumentation.Application.DebuggeeRuntimeOrchestrator orchestrator,
        ProjectRuntimeInstanceBase runtimeInstance,
        object boxedValue,
        int iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            // Allocating an array literal every time is the same shape as the capture in the probe that ProbeWeaver weaves in
            orchestrator.RecordTraceValues(3, runtimeInstance, [boxedValue]);
        }

        stopwatch.Stop();
        return stopwatch.Elapsed;
    }

    /// <summary>The baseline equivalent to no instrumentation (a loop of the same shape without the instrumentation calls). Consuming the accumulated value prevents removal by the JIT.</summary>
    private static TimeSpan RunBaselineLoop(long iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        long survived = 0;
        for (long i = 0; i < iterations; i++)
        {
            survived += i & 1;
        }

        stopwatch.Stop();
        Assert.True(survived >= 0);
        return stopwatch.Elapsed;
    }

    private static void WriteResult(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        File.AppendAllText(
            Path.Combine(Path.GetTempPath(), ResultFileName),
            line + Environment.NewLine);
        Console.WriteLine(line);
    }

    private sealed class BenchmarkProjectRuntimeInstance : ProjectRuntimeInstanceBase
    {
        protected override Type? ResolveStaticType(int staticTypeId) => null;
    }
}
