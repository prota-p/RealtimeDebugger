using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.Tests.Unit.UI.Code;

/// <summary>The content of the held mark (shown by Code, Values, and the observation sets pane).</summary>
public sealed class HeldMarkerTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    /// <summary>The count is of threads, with infinite and finite separate (3 if one statement has 3 threads). The limit is the longest among the finite threads (none if there is no finite one).</summary>
    [Fact]
    public void Of_ShouldCountThreads_SeparatingInfiniteFromFinite()
    {
        Assert.Equal(new HeldMarker(new HeldCount(3, 0), At, LimitMs: null), HeldMarker.Of(new HeldStatement(0, [Thread(1, null), Thread(2, null), Thread(3, null)], At)));
        Assert.Equal(new HeldMarker(new HeldCount(0, 2), At, LimitMs: 500), HeldMarker.Of(new HeldStatement(0, [Thread(1, 300), Thread(2, 500)], At)));
        Assert.Equal(new HeldMarker(new HeldCount(1, 1), At, LimitMs: 300), HeldMarker.Of(new HeldStatement(0, [Thread(1, 300), Thread(2, null)], At)));
    }

    /// <summary>Combining adds per kind, takes the earliest time, and takes the longer limit.</summary>
    [Fact]
    public void Combine_ShouldAddPerKind_AndKeepTheEarliestAndTheLongestLimit()
    {
        var first = new HeldMarker(new HeldCount(1, 0), At.AddSeconds(5), LimitMs: null);
        var second = new HeldMarker(new HeldCount(2, 1), At, LimitMs: 700);

        Assert.Equal(first, HeldMarker.Combine(null, first));
        Assert.Equal(new HeldMarker(new HeldCount(3, 1), At, LimitMs: 700), HeldMarker.Combine(first, second));
    }

    /// <summary>The color kind of the segment underline and the line number is infinite if even one thread is infinite.</summary>
    [Fact]
    public void Kind_ShouldBeInfinite_WhenAnyThreadIsHeldWithoutLimit()
    {
        Assert.Equal(HeldKind.Infinite, new HeldCount(1, 4).Kind);
        Assert.Equal(HeldKind.Finite, new HeldCount(0, 4).Kind);
        Assert.Null(HeldCount.None.Kind);
    }

    /// <summary>
    /// The held mark of a line in Code is the total of the threads of the held statements starting on that line (infinite and finite separately). A multi-line statement has the mark only on the line where it starts,
    /// and the continuation lines have only the segment underline and the line number color. The color kind of lines and segments is infinite if even one thread is infinite.
    /// </summary>
    [Fact]
    public void BuildLine_ShouldPutTheHeldMark_OnTheLineWhereHeldStatementsStart()
    {
        var run = new UiProjectStateBuilder()
            .WithFile("Program.cs")
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 1, endColumn: 3)
            .WithStatement(fileIndex: 0, startLine: 1, endLine: 1, startColumn: 3, endColumn: 6)
            .WithStatement(fileIndex: 0, startLine: 2, endLine: 3)
            .AtTick(100)
            .WithHeldLimits(statementId: 0, null, null)
            .WithHeldLimits(statementId: 1, 500)
            .WithHeldLimits(statementId: 2, 300, 300, 300)
            .Build();

        var lines = CodeProjectionLines.All(run.Projects.Single(), run.TickSeq, fileIndex: 0, ["line1", "line2", "line3", "line4"]);

        Assert.Equal(new HeldCount(2, 1), lines[0].StartingHeld?.Threads);
        Assert.Equal(new HeldCount(0, 3), lines[1].StartingHeld?.Threads);
        Assert.Equal([null, null], lines.Skip(2).Select(line => line.StartingHeld));
        Assert.Equal([HeldKind.Infinite, HeldKind.Finite, HeldKind.Finite, null], lines.Select(line => line.HeldKind));
        Assert.Equal([HeldKind.Infinite, HeldKind.Finite], lines[0].Segments.Where(segment => segment.Held is not null).Select(segment => segment.Held!.Threads.Kind));
    }

    private static HeldThread Thread(int threadId, int? limitMs) => new(threadId, 0, At, limitMs, StartSeq: (ulong)threadId);
}
