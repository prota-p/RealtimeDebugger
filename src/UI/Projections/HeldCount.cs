using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The kind of the held mark (told apart by color. The shape is the same).</summary>
public enum HeldKind
{
    /// <summary>An infinite wait (does not move until a person releases it).</summary>
    Infinite,

    /// <summary>A finite wait (ends by itself if left alone).</summary>
    Finite,
}

/// <summary>The number of held threads. Infinite and finite are not mixed (if there are both, two marks are placed side by side).</summary>
/// <param name="Infinite">The number of threads held infinitely (no limit).</param>
/// <param name="Finite">The number of threads in a finite wait.</param>
public readonly record struct HeldCount(int Infinite, int Finite)
{
    public static readonly HeldCount None = default;

    public bool IsEmpty => Infinite == 0 && Finite == 0;

    /// <summary>The color of the underline of the statement's span and of the line number: infinite if even one is infinite. Null if none is held.</summary>
    public HeldKind? Kind => Infinite > 0 ? HeldKind.Infinite : Finite > 0 ? HeldKind.Finite : null;

    /// <summary>Counts the threads held at one statement (this is the one place that defines how to count).</summary>
    public static HeldCount Of(HeldStatement statement)
    {
        var infinite = 0;
        foreach (var thread in statement.Threads)
        {
            if (thread.LimitMs is null)
            {
                infinite++;
            }
        }

        return new HeldCount(infinite, statement.Threads.Count - infinite);
    }

    public static HeldCount operator +(HeldCount left, HeldCount right) =>
        new(left.Infinite + right.Infinite, left.Finite + right.Finite);
}
