using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace MemberAccessBench;

/// <summary>
/// A microbenchmark that shows the fixed cost of instrumentation for each form of member access (next to FibBench; instrumented / not instrumented is <c>-p:RtdbInstrument=false</c>).
/// Measures, in the worst form where the work per operation is minimal, how many statements a property access amounts to and the construction of a type with initializers.
/// </summary>
internal static class Program
{
    private const int Iterations = 50_000_000;
    private const int Constructions = 10_000_000;

    private static void Main()
    {
        // Warm up the JIT (not measured)
        PropertyLoop(1_000);
        FieldLoop(1_000);
        ConstructionLoop(1_000);

        Measure("property", () => PropertyLoop(Iterations));
        Measure("field", () => FieldLoop(Iterations));
        Measure("construction", () => ConstructionLoop(Constructions));
    }

    private static void Measure(string name, Func<long> run)
    {
        var stopwatch = Stopwatch.StartNew();
        var result = run();
        stopwatch.Stop();
        Console.WriteLine($"{name}: {stopwatch.ElapsedMilliseconds} ms (result={result})");
    }

    // One get and one set of an auto-property. FieldLoop writes the same work with a field
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long PropertyLoop(int count)
    {
        var point = new PropertyPoint();
        long sum = 0;
        for (var i = 0; i < count; i++)
        {
            point.Y = i;
            sum += point.Y;
        }

        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long FieldLoop(int count)
    {
        var point = new FieldPoint();
        long sum = 0;
        for (var i = 0; i < count; i++)
        {
            point.Y = i;
            sum += point.Y;
        }

        return sum;
    }

    // A type with 2 initializers and 2 ctors (the initializers become statements shared by the 2 ctors)
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long ConstructionLoop(int count)
    {
        long sum = 0;
        for (var i = 0; i < count; i++)
        {
            var order = new Order();
            sum += order.Count;
        }

        return sum;
    }
}

internal sealed class PropertyPoint
{
    public int Y { get; set; }
}

internal sealed class FieldPoint
{
    public int Y;
}

internal sealed class Order
{
    private int _count = 1;
    private int _step = 2;

    public Order()
    {
    }

    public Order(int count)
    {
        _count = count;
    }

    public int Count => _count + _step;
}
