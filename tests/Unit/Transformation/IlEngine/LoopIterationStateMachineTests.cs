using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Loops in state machines (async, iterators, async iterators): even with <c>await</c> / <c>yield</c> in the body, they are found as loops with one head,
/// and a resume does not pass the head (iterations stay the number of times the head was passed). Iterations are counted on the node of the state machine (a field).
/// </summary>
public sealed class LoopIterationStateMachineTests
{
    private const string Source = """
        namespace Corpus;

        public class AsyncLoops
        {
            public async Task<int> AwaitInLoop(int n)
            {
                var sum = 0;
                for (var i = 0; i < n; i++)
                {
                    await Task.Yield();
                    sum += i;
                }

                return sum;
            }

            public IEnumerable<int> YieldInLoop(int n)
            {
                var k = 0;
                while (k < n)
                {
                    yield return k;
                    k++;
                }
            }

            public IEnumerable<int> YieldInForeach(int[] items)
            {
                foreach (var item in items.AsEnumerable())
                {
                    yield return item * 2;
                }
            }

            public async Task<int> AwaitInTryInLoop(int n)
            {
                var total = 0;
                for (var t = 0; t < n; t++)
                {
                    try
                    {
                        await Task.Yield();
                        total += t;
                    }
                    finally
                    {
                        total += 10;
                    }
                }

                return total;
            }

            public async IAsyncEnumerable<int> AsyncIterator(int n)
            {
                for (var a = 0; a < n; a++)
                {
                    await Task.Yield();
                    yield return a + 100;
                }
            }

            public async Task<int> NestedAwait(int rows, int columns)
            {
                var cells = 0;
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < columns; c++)
                    {
                        await Task.Yield();
                        cells++;
                    }
                }

                return cells;
            }

            public async Task<int> AwaitAfterLoop(int n)
            {
                var plain = 0;
                for (var p = 0; p < n; p++)
                {
                    plain += p;
                }

                await Task.Yield();
                return plain;
            }

            public async Task<int> DrainAsyncIterator(int n)
            {
                var drained = 0;
                await foreach (var value in AsyncIterator(n))
                {
                    drained += value;
                }

                return drained;
            }

            public int DrainThroughLinq(int n)
            {
                var linq = 0;
                foreach (var kept in YieldInLoop(n).Where(x => x >= 0))
                {
                    linq += kept;
                }

                return linq;
            }

            public async Task<int> AwaitInHead(int n)
            {
                var polled = 0;
                while (await MoreAsync(polled, n))
                {
                    polled++;
                }

                return polled;
            }

            private async Task<bool> MoreAsync(int at, int n)
            {
                await Task.Yield();
                return at < n;
            }

            public async Task<int> TwoAwaitsInTryInLoop(int n)
            {
                var twice = 0;
                for (var w = 0; w < n; w++)
                {
                    try
                    {
                        await Task.Yield();
                        twice += w;
                        await Task.Yield();
                        twice += 100;
                    }
                    finally
                    {
                        twice += 1000;
                    }
                }

                return twice;
            }

            public async Task<int> AwaitsAroundTryInLoop(int n)
            {
                var around = 0;
                for (var v = 0; v < n; v++)
                {
                    await Task.Yield();
                    try
                    {
                        await Task.Yield();
                        around += v;
                        await Task.Yield();
                    }
                    finally
                    {
                        around += 10;
                    }
                }

                return around;
            }
        }
        """;

    private static readonly string[] Lines = Source.Split('\n');

    private static (ProjectInstrumentationMap Map, LoadedCorpus Loaded, object Loops) Load(OptimizationLevel optimization)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["AsyncLoops.cs"] = Source }, optimization);
        var result = IlEngineHarness.Instrument(corpus);
        var loaded = IlEngineHarness.Load(result);
        return (result.Map!, loaded, Activator.CreateInstance(loaded.Assembly.GetType("Corpus.AsyncLoops")!)!);
    }

    private static int StatementAt(ProjectInstrumentationMap map, string text)
    {
        var line = Array.FindIndex(Lines, candidate => candidate.Contains(text, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, text);
        return map.StatementMappings.FindIndex(statement => statement.Span.StartLine == line);
    }

    private static string Excerpt(ProjectInstrumentationMap map, int statementId)
    {
        var span = map.StatementMappings[statementId].Span;
        var line = Lines[span.StartLine - 1].TrimEnd('\r');
        var end = span.EndLine == span.StartLine ? Math.Min(span.EndColumn - 1, line.Length) : line.Length;
        return line[(span.StartColumn - 1)..end];
    }

    private static string? LoopHeadOf(ProjectInstrumentationMap map, string text)
    {
        var loopId = map.StatementMappings[StatementAt(map, text)].LoopId;
        return loopId < 0 ? null : Excerpt(map, map.LoopMappings[loopId].HeadStatementId);
    }

    private static void EnableEntryOf(LoadedCorpus loaded, ProjectInstrumentationMap map, string text)
        => loaded.NodeEntries.Add(map.StatementMappings[StatementAt(map, text)].ExecutionNodeEntryStatementId);

    /// <summary>Takes only the slot position and the iteration number from the records of advancing iterations ("loop node position/count iteration [inner]").</summary>
    private static List<string> Advances(LoadedCorpus loaded)
    {
        return [.. loaded.NodeLog
            .Where(line => line.StartsWith("loop ", StringComparison.Ordinal))
            .Select(line => line.Split(' '))
            .Select(parts => $"{parts[2]}:{parts[3]}")];
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldFindLoopsWithAwaitOrYieldInside_AsLoopsWithOneHead(OptimizationLevel optimization)
    {
        var (map, loaded, _) = Load(optimization);
        loaded.Dispose();

        Assert.Equal("i < n", LoopHeadOf(map, "sum += i;"));
        Assert.Equal("i < n", LoopHeadOf(map, "await Task.Yield();"));
        Assert.Equal("while (k < n)", LoopHeadOf(map, "yield return k;"));
        Assert.Equal("while (k < n)", LoopHeadOf(map, "k++;"));
        Assert.Equal("in", LoopHeadOf(map, "yield return item * 2;"));
        // An await inside try (the dispatch has 2 stages), and its finally
        Assert.Equal("t < n", LoopHeadOf(map, "total += t;"));
        Assert.Equal("t < n", LoopHeadOf(map, "total += 10;"));
        Assert.Equal("a < n", LoopHeadOf(map, "yield return a + 100;"));
        Assert.Equal("c < columns", LoopHeadOf(map, "cells++;"));
        Assert.Equal("p < n", LoopHeadOf(map, "plain += p;"));
        Assert.Equal("in", LoopHeadOf(map, "drained += value;"));
        // Two or more awaits inside try (the dispatch checks the range of the state with greater/less comparisons)
        Assert.Equal("w < n", LoopHeadOf(map, "twice += w;"));
        Assert.Equal("w < n", LoopHeadOf(map, "twice += 100;"));
        Assert.Equal("w < n", LoopHeadOf(map, "twice += 1000;"));
        Assert.Equal("v < n", LoopHeadOf(map, "around += v;"));
        Assert.Equal("v < n", LoopHeadOf(map, "around += 10;"));

        // Statements before and after the loop are outside
        Assert.Null(LoopHeadOf(map, "var sum = 0;"));
        Assert.Null(LoopHeadOf(map, "return sum;"));
        Assert.Null(LoopHeadOf(map, "return plain;"));
        Assert.Empty(map.LoopUnanalyzedEntryStatementIds);

        // Nesting: the parent of the inner loop is the outer loop
        var inner = map.StatementMappings[StatementAt(map, "cells++;")].LoopId;
        Assert.Equal("r < rows", Excerpt(map, map.LoopMappings[map.LoopMappings[inner].ParentLoopId].HeadStatementId));
    }

    /// <summary>A resume after an await does not pass the head: it stays n iterations + the last evaluation that decides to leave.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldAdvanceOncePerIteration_AcrossAwaits(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "sum += i;");

        Assert.Equal(3, loaded.Invoke("Corpus.AsyncLoops", "AwaitInLoop", loops, 3));
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3", "0/1:4"], Advances(loaded));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldAdvanceOncePerIteration_AcrossAwaitsInsideTry_AndNestedLoops(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "total += t;");
        EnableEntryOf(loaded, map, "cells++;");

        Assert.Equal(21, loaded.Invoke("Corpus.AsyncLoops", "AwaitInTryInLoop", loops, 2));
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3"], Advances(loaded));
        loaded.ClearNodeLog();

        // When the outer advances, the inner counts again from 1 (even across awaits)
        Assert.Equal(4, loaded.Invoke("Corpus.AsyncLoops", "NestedAwait", loops, 2, 2));
        Assert.Equal(
            ["0/2:1", "1/2:1", "1/2:2", "1/2:3", "0/2:2", "1/2:1", "1/2:2", "1/2:3", "0/2:3"],
            Advances(loaded));
    }

    /// <summary>A loop with two or more awaits inside try (the form that dispatches by the range of the state with greater/less comparisons) also advances only once per iteration across awaits.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldAdvanceOncePerIteration_WhenTheTryHoldsSeveralAwaits(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "twice += w;");
        EnableEntryOf(loaded, map, "around += v;");

        Assert.Equal(2201, loaded.Invoke("Corpus.AsyncLoops", "TwoAwaitsInTryInLoop", loops, 2));
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3"], Advances(loaded));
        loaded.ClearNodeLog();

        Assert.Equal(21, loaded.Invoke("Corpus.AsyncLoops", "AwaitsAroundTryInLoop", loops, 2));
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3"], Advances(loaded));
    }

    /// <summary>Iterators: even when it leaves at a yield and is driven again, iterations stay the number of times the head was passed.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldAdvanceOncePerIteration_AcrossYields(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "yield return k;");
        EnableEntryOf(loaded, map, "yield return item * 2;");

        loaded.Invoke("Corpus.AsyncLoops", "YieldInLoop", loops, 3);
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3", "0/1:4"], Advances(loaded));
        loaded.ClearNodeLog();

        // A yield inside foreach (with the try / finally of the iterator)
        loaded.Invoke("Corpus.AsyncLoops", "YieldInForeach", loops, new[] { 1, 2 });
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3"], Advances(loaded));
    }

    /// <summary>Async iterators: they cross both awaits and yields. The driving await foreach also counts on its own node.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldAdvanceOncePerIteration_InAsyncIterators(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "yield return a + 100;");

        Assert.Equal(201, loaded.Invoke("Corpus.AsyncLoops", "DrainAsyncIterator", loops, 2));
        // Only the async iterator has a node (the driving side has no Tracepoint)
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3"], Advances(loaded));
        loaded.ClearNodeLog();

        loaded.NodeEntries.Clear();
        EnableEntryOf(loaded, map, "drained += value;");
        Assert.Equal(201, loaded.Invoke("Corpus.AsyncLoops", "DrainAsyncIterator", loops, 2));
        Assert.Equal(["0/1:1", "0/1:2", "0/1:3"], Advances(loaded));
    }

    /// <summary>
    /// A state machine also remembers the current loop in the node (a field) before a statement. An async iterator first advanced from the head (in) of the driving await foreach
    /// becomes a node at that time. The entry is the one for iterators, and the current loop has the head statement mark (at run time, these two make the parent the outside of the loop).
    /// Later resumes do not make the node again.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldTellTheCurrentLoop_InStateMachines(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "yield return a + 100;");
        EnableEntryOf(loaded, map, "drained += value;");
        var iterator = map.StatementMappings[StatementAt(map, "yield return a + 100;")].ExecutionNodeEntryStatementId;
        var drainLoop = map.StatementMappings[StatementAt(map, "drained += value;")].LoopId;

        Assert.Equal(201, loaded.Invoke("Corpus.AsyncLoops", "DrainAsyncIterator", loops, 2));

        Assert.Equal([$"{iterator} in {drainLoop} head iterator"], loaded.ChildLog);
    }

    /// <summary>An iterator advanced from the head of a foreach with node-less LINQ in between also goes through the iterator entry with the head statement mark.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldEnterAsIterator_WhenDrivenFromTheLoopHeadThroughLinq(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "yield return k;");
        EnableEntryOf(loaded, map, "linq += kept;");
        var iterator = map.StatementMappings[StatementAt(map, "yield return k;")].ExecutionNodeEntryStatementId;
        var linqLoop = map.StatementMappings[StatementAt(map, "linq += kept;")].LoopId;

        Assert.Equal(3, loaded.Invoke("Corpus.AsyncLoops", "DrainThroughLinq", loops, 3));

        Assert.Equal([$"{iterator} in {linqLoop} head iterator"], loaded.ChildLog);
    }

    /// <summary>An async method called from the head statement does not go through the iterator entry (it is a separate node per iteration, and its parent stays that iteration).</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldNotEnterAsIterator_WhenAnAsyncMethodIsCalledFromTheLoopHead(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "return at < n;");
        EnableEntryOf(loaded, map, "polled++;");
        var more = map.StatementMappings[StatementAt(map, "return at < n;")].ExecutionNodeEntryStatementId;
        var pollLoop = map.StatementMappings[StatementAt(map, "polled++;")].LoopId;

        Assert.Equal(1, loaded.Invoke("Corpus.AsyncLoops", "AwaitInHead", loops, 1));

        Assert.Equal([$"{more} in {pollLoop} head", $"{more} in {pollLoop} head"], loaded.ChildLog);
    }

    /// <summary>
    /// A record of the current behavior (to be fixed in B308): when a finished iterator object is driven again on the same thread, the compiler reuses the same object,
    /// so the node stays the first one (it does not become a new node), and iterations continue the numbering.
    /// </summary>
    [Fact]
    public void Reenumeration_ShouldContinueInTheSameNode_BecauseTheCompilerReusesTheIteratorObject()
    {
        var (map, loaded, loops) = Load(OptimizationLevel.Debug);
        using var _ = loaded;
        EnableEntryOf(loaded, map, "yield return k;");

        // Invoke drives it to the end once (1 iteration + the last evaluation). Then once more
        var sequence = (IEnumerable<int>)loaded.Invoke("Corpus.AsyncLoops", "YieldInLoop", loops, 1)!;
        Assert.Equal(1, sequence.Count());

        Assert.Equal(["0/1:1", "0/1:2", "0/1:3", "0/1:4"], Advances(loaded));
        Assert.Single(loaded.NodeLog, line => line.StartsWith("enter ", StringComparison.Ordinal));
    }

    /// <summary>A state machine without a node (no Tracepoint) does not count.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldNotCount_WhenTheStateMachineHasNoNode(OptimizationLevel optimization)
    {
        var (_, loaded, loops) = Load(optimization);
        using var _ = loaded;

        Assert.Equal(3, loaded.Invoke("Corpus.AsyncLoops", "AwaitInLoop", loops, 3));
        loaded.Invoke("Corpus.AsyncLoops", "YieldInLoop", loops, 2);

        Assert.Empty(Advances(loaded));
    }
}
