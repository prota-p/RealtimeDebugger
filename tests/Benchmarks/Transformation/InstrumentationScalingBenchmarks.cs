using System.Diagnostics;
using System.Text;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Fixtures.Transformation;

namespace RealtimeDebugger.Tests.Benchmarks.Transformation;

/// <summary>
/// Measures how the time to instrument grows with the size of the code: one method with many statements (plain, async, constructor) and one file with many methods.
/// The guard is on the growth (the time for twice the code), so that an algorithm quadratic in the size of a method or of a file turns it red.
/// </summary>
/// <remarks>
/// It is explicit to exclude it from normal test runs. Example:
/// <c>dotnet run --project tests/Benchmarks/RealtimeDebugger.Tests.Benchmarks.csproj -c Release -- -class "RealtimeDebugger.Tests.Benchmarks.Transformation.InstrumentationScalingBenchmarks" -explicit only</c>
/// </remarks>
public sealed class InstrumentationScalingBenchmarks
{
    /// <summary>Linear growth is 2. A quadratic step that dominates gives close to 4; the margin below 3 is for noise and for the allocation of larger lists.</summary>
    private const double MaxGrowthForDoubleSize = 3.0;

    [Theory(Explicit = true)]
    [InlineData("plain")]
    [InlineData("async")]
    [InlineData("constructor")]
    public void InstrumentingOneLargeMethod_ShouldGrowLinearly(string shape)
    {
        const int statements = 4_000;
        AssertLinear(
            $"one {shape} method",
            statements,
            size => LargeMethod(shape, size),
            maxMsAtDoubleSize: 10_000);
    }

    [Fact(Explicit = true)]
    public void InstrumentingManyMethodsInOneFile_ShouldGrowLinearly()
    {
        const int methods = 4_000;
        AssertLinear(
            "one file of small methods",
            methods,
            ManyMethods,
            maxMsAtDoubleSize: 10_000);
    }

    private static void AssertLinear(string label, int size, Func<int, string> source, double maxMsAtDoubleSize)
    {
        // Warm up the JIT with a small input of the same shape, so that the first measurement is not the compilation of the rewriter itself
        Measure(source(200), rounds: 2);

        var (small, smallStatements) = Measure(source(size), rounds: 3);
        var (large, largeStatements) = Measure(source(size * 2), rounds: 3);
        var growth = large / small;
        Console.WriteLine(
            $"Instrument ({label}): {size} → {small:F0} ms ({smallStatements} statements), {size * 2} → {large:F0} ms ({largeStatements} statements), growth ×{growth:F2}");

        Assert.True(growth < MaxGrowthForDoubleSize, $"{label}: twice the code took ×{growth:F2} the time (>= ×{MaxGrowthForDoubleSize})");
        Assert.True(large < maxMsAtDoubleSize, $"{label}: {size * 2} took {large:F0} ms (>= {maxMsAtDoubleSize} ms)");
    }

    private static (double BestMs, int Statements) Measure(string source, int rounds)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Generated.cs"] = source }, OptimizationLevel.Debug);
        var best = double.MaxValue;
        var statements = 0;
        for (var round = 0; round < rounds; round++)
        {
            var stopwatch = Stopwatch.StartNew();
            var result = IlEngineHarness.Instrument(corpus);
            stopwatch.Stop();
            Assert.NotNull(result.AssemblyImage);
            statements = result.Map!.StatementMappings.Count;
            best = Math.Min(best, stopwatch.Elapsed.TotalMilliseconds);
        }

        return (best, statements);
    }

    private static string LargeMethod(string shape, int statements)
    {
        var source = new StringBuilder("namespace Generated;\npublic class Large\n{\n    public long Total;\n");
        source.AppendLine(shape switch
        {
            "plain" => "    public long Run(int seed)\n    {",
            "async" => "    public async Task<long> Run(int seed)\n    {",
            _ => "    public Large(int seed) : base()\n    {",
        });
        source.AppendLine("        int a = seed, b = 1, c = 2, d = 3, e = 4, f = 5, g = 6, h = 7; long total = 0; string text = \"\";");
        // The loop around the body makes branches that span the whole method (the ones that stay in the long form)
        source.AppendLine("        do {");
        for (var index = 0; index < statements; index++)
        {
            source.AppendLine((index % 100) switch
            {
                10 => "            for (var i = 0; i < 2; i++) { e += i; }",
                20 => "            try { f = a / (b | 1); } catch (Exception) { g++; }",
                30 => "            switch (a & 3) { case 0: h++; break; case 1: h--; break; default: h = 0; break; }",
                40 => "            text = a.ToString();",
                50 when shape == "async" => "            await Task.Yield();",
                _ => (index % 3) switch
                {
                    0 => "            if (a > c) { d++; }",
                    1 => "            a += b;",
                    _ => "            total += a ^ d;",
                },
            });
        }

        source.AppendLine("        } while (seed < 0);");
        source.AppendLine("        Total = total + text.Length + e + f + g + h;");
        if (shape != "constructor")
        {
            source.AppendLine("        return Total;");
        }

        source.AppendLine("    }\n}");
        return source.ToString();
    }

    private static string ManyMethods(int methods)
    {
        var source = new StringBuilder("namespace Generated;\npublic class Many\n{\n");
        for (var index = 0; index < methods; index++)
        {
            source.AppendLine($"    public int M{index}(int a)\n    {{\n        var b = a + {index};\n        if (b > 10) {{ b--; }}\n        return b;\n    }}");
        }

        source.AppendLine("}");
        return source.ToString();
    }
}
