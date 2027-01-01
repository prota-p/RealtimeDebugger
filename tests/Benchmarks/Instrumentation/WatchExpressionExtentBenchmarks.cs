using System.Diagnostics;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;

namespace RealtimeDebugger.Tests.Benchmarks.Instrumentation;

/// <summary>
/// A simple measurement of a hit of a Watch Expression with an extent written: the time and allocation per hit without an expression, with an expression without an extent (summary only), and with an expression with an extent (copies 10 elements × 3 members).
/// </summary>
/// <remarks>The steps to run it and the rules for order-of-magnitude guards are in docs/ja/development/benchmarks.md. Members are measured in the state where they are read with the remembered reader (after warm-up).</remarks>
public sealed class WatchExpressionExtentBenchmarks
{
    private const string ResultFileName = "rtdg-observation-benchmarks.txt";
    private const int Iterations = 200_000;
    private const string Expression = "order.Lines";

    [Fact(Explicit = true)]
    public void CaptureWithExtent_ShouldStayWithinTimeGuard()
    {
        var order = new Order();
        var none = Measure(order);
        var summaryOnly = Measure(order, new WatchExpressionRequest(3, Expression));
        var copied = Measure(order, new WatchExpressionRequest(3, Expression, TraceValueExtent.ForWatch(depth: 1, elements: 10, chars: null)));

        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Watch Expression extent (1 local, List of 10 x 3 members): " +
            $"no expression {none.Ns:F1} ns・{none.Bytes:F0} bytes, summary only {summaryOnly.Ns:F1} ns・{summaryOnly.Bytes:F0} bytes, " +
            $"elements 10 + depth 1 {copied.Ns:F1} ns・{copied.Bytes:F0} bytes ({Iterations:N0} iterations x3)";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), ResultFileName), line + Environment.NewLine);
        Console.WriteLine(line);

#if !DEBUG
        // Order-of-magnitude guard: about 10 times the measured value (2026-12-21, Release, VM). Watches only for regressions on the level of a lock or synchronous I/O mixing into the reads and allocations for the 40 copied nodes
        Assert.True(copied.Ns < 60_000.0, $"A hit that copies 10 elements with 3 members took {copied.Ns:F1} ns (guard: 60,000 ns).");
#endif
    }

    private static (double Ns, double Bytes) Measure(Order order, params WatchExpressionRequest[] entries)
    {
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(ProjectRuntimeStateFactory.Create(statementCount: 8, statementId: 3, ("order", typeof(Order))));
        var runtimeInstance = new BenchmarkProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer(capacity: 16));
        projectState.ApplyTracepointSnapshot([0b1000]);
        Assert.All(
            projectState.ApplyWatchExpressionSnapshot(entries, DebuggeeRuntimeGraphFactory.CreateExpressionCompiler(), DebuggeeRuntimeGraphFactory.CreateInspectionService()),
            result => Assert.True(result.IsAccepted, result.ErrorSummary));

        RunLoop(orchestrator, runtimeInstance, order, 100_000);

        var (bestNs, bytes) = (double.MaxValue, 0.0);
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var ns = RunLoop(orchestrator, runtimeInstance, order, Iterations).TotalMilliseconds * 1_000_000.0 / Iterations;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            if (ns < bestNs)
            {
                (bestNs, bytes) = (ns, (double)allocated / Iterations);
            }
        }

        return (bestNs, bytes);
    }

    private static TimeSpan RunLoop(DebuggeeRuntimeOrchestrator orchestrator, ProjectRuntimeInstanceBase runtimeInstance, Order order, int iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            orchestrator.RecordTraceValues(3, runtimeInstance, [order]);
        }

        stopwatch.Stop();
        return stopwatch.Elapsed;
    }

    public sealed class Line(string sku, int quantity, decimal price)
    {
        public string Sku { get; } = sku;

        public int Quantity { get; } = quantity;

        public decimal Price { get; } = price;
    }

    public sealed class Order
    {
        public List<Line> Lines { get; } = [.. Enumerable.Range(0, 10).Select(i => new Line("SKU-" + i, i, i * 1.5m))];
    }

    private sealed class BenchmarkProjectRuntimeInstance : ProjectRuntimeInstanceBase
    {
        protected override Type? ResolveStaticType(int staticTypeId) => null;
    }
}
