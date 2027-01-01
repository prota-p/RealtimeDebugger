using System.Diagnostics;

namespace FibBench;

/// <summary>
/// A replication of the Fib benchmark in Table IV of the ICST2019 paper.
/// Shows how many times the fixed cost of instrumentation multiplies the run time, in a program whose real work per statement is minimal.
/// Switch between instrumented / not instrumented with <c>-p:RtdbInstrument=false</c> (tests/Debuggees/Directory.Build.targets).
/// </summary>
internal static class Program
{
    private const int N = 20;
    private const int Iterations = 5000;

    private static void Main()
    {
        // Warm up the JIT (not measured)
        for (var warmup = 0; warmup < 100; warmup++)
        {
            Fib(N);
        }

        var stopwatch = Stopwatch.StartNew();
        long sum = 0;
        for (var i = 0; i < Iterations; i++)
        {
            sum += Fib(N);
        }

        stopwatch.Stop();

        Console.WriteLine($"Fib({N}) x {Iterations} : {stopwatch.ElapsedMilliseconds} ms (sum={sum})");
    }

    // The same naive recursion as ICST2019. One call executes only 2 statements,
    // and each has only a few ns of real work (= the condition where the fixed cost dominates)
    private static long Fib(int n)
    {
        if (n <= 1)
        {
            return n;
        }

        return Fib(n - 1) + Fib(n - 2);
    }
}
