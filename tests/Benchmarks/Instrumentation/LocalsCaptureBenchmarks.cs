using System.Diagnostics;
using RealtimeDebugger.Instrumentation.Application;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Public.Instrumentation;
using RealtimeDebugger.Tests.Fixtures.Instrumentation;

namespace RealtimeDebugger.Tests.Benchmarks.Instrumentation;

/// <summary>
/// A simple measurement of how much the Locals summary weighs in a hit: for a hit with 6 variables and 1 sequence (2 ints, string, decimal, DateTime, record, a List of 10),
/// measures the time and allocation per hit with Locals taken / not taken / not taken with just one expression.
/// </summary>
/// <remarks>The steps to run it and the rules for order-of-magnitude guards are in docs/ja/development/benchmarks.md. The whole is run in 2 passes and the 2nd is used (the start of the 1st measures the middle of JIT tier-up).</remarks>
public sealed class LocalsCaptureBenchmarks
{
    private const string ResultFileName = "rtdg-observation-benchmarks.txt";
    private const int Iterations = 200_000;
    private const int StatementId = 3;
    private const int TracepointBits = 1 << StatementId;

    private static readonly (string Name, Type StaticType)[] Locals =
    [
        ("i", typeof(int)), ("total", typeof(int)), ("sku", typeof(string)), ("price", typeof(decimal)),
        ("at", typeof(DateTime)), ("customer", typeof(Customer)), ("lines", typeof(List<Line>)),
    ];

    [Fact(Explicit = true)]
    public void HitWithSevenLocals_ShouldStayWithinTimeGuard()
    {
        object?[] variables =
        [
            7, 123, "SKU-7", 10.5m, new DateTime(2026, 12, 21, 10, 0, 0), new Customer("Alice", 42),
            Enumerable.Range(0, 10).Select(i => new Line("SKU-" + i, i)).ToList(),
        ];

        (double Ns, double Bytes) recorded = default, notRecorded = default, oneExpression = default;
        for (var pass = 0; pass < 2; pass++)
        {
            recorded = Measure(variables, recordsLocals: true);
            notRecorded = Measure(variables, recordsLocals: false);
            oneExpression = Measure(variables, recordsLocals: false, new WatchExpressionRequest(StatementId, "customer.Name"));
        }

        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} Locals capture (6 locals + 1 List of 10): " +
            $"recorded {recorded.Ns:F1} ns・{recorded.Bytes:F0} bytes, not recorded {notRecorded.Ns:F1} ns・{notRecorded.Bytes:F0} bytes, " +
            $"not recorded + 1 expression {oneExpression.Ns:F1} ns・{oneExpression.Bytes:F0} bytes ({Iterations:N0} iterations x3, 2nd pass)";
        File.AppendAllText(Path.Combine(Path.GetTempPath(), ResultFileName), line + Environment.NewLine);
        Console.WriteLine(line);

#if !DEBUG
        // Order-of-magnitude guard: about 10 times the measured value (2026-12-21, Release, VM). Watches only for regressions on the level of a lock or synchronous I/O mixing into the 7 summaries
        Assert.True(recorded.Ns < 7_000.0, $"A hit with 7 locals took {recorded.Ns:F1} ns (guard: 7,000 ns).");
#endif
    }

    private static (double Ns, double Bytes) Measure(object?[] variables, bool recordsLocals, params WatchExpressionRequest[] entries)
    {
        var projectRepository = new ProjectRuntimeRepository();
        var projectState = projectRepository.Register(ProjectRuntimeStateFactory.Create(statementCount: 8, StatementId, Locals));
        var runtimeInstance = new BenchmarkProjectRuntimeInstance();
        runtimeInstance.BindRuntimeState(projectState);
        var orchestrator = DebuggeeRuntimeGraphFactory.CreateOrchestrator(projectRepository, new TraceEventBuffer(capacity: 16));
        projectState.ApplyTracepointSnapshot([TracepointBits], recordsLocals ? [] : [TracepointBits]);
        Assert.All(
            projectState.ApplyWatchExpressionSnapshot(entries, DebuggeeRuntimeGraphFactory.CreateExpressionCompiler(), DebuggeeRuntimeGraphFactory.CreateInspectionService()),
            result => Assert.True(result.IsAccepted, result.ErrorSummary));

        RunLoop(orchestrator, runtimeInstance, variables, 100_000);

        var (bestNs, bytes) = (double.MaxValue, 0.0);
        for (var round = 0; round < 3; round++)
        {
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var ns = RunLoop(orchestrator, runtimeInstance, variables, Iterations).TotalMilliseconds * 1_000_000.0 / Iterations;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            if (ns < bestNs)
            {
                (bestNs, bytes) = (ns, (double)allocated / Iterations);
            }
        }

        return (bestNs, bytes);
    }

    private static TimeSpan RunLoop(DebuggeeRuntimeOrchestrator orchestrator, ProjectRuntimeInstanceBase runtimeInstance, object?[] variables, int iterations)
    {
        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            orchestrator.RecordTraceValues(StatementId, runtimeInstance, variables);
        }

        stopwatch.Stop();
        return stopwatch.Elapsed;
    }

    public sealed record Customer(string Name, int Id);

    public sealed class Line(string sku, int quantity)
    {
        public string Sku { get; } = sku;

        public int Quantity { get; } = quantity;
    }

    private sealed class BenchmarkProjectRuntimeInstance : ProjectRuntimeInstanceBase
    {
        protected override Type? ResolveStaticType(int staticTypeId) => null;
    }
}
