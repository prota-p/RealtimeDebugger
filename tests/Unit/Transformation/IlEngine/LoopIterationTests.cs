using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Verifies the analysis of loops (naming by the head statement, nesting, which loop a statement is in) and the instrumentation that counts iterations (once per pass of the head statement, resetting the inner, not counting without a node)
/// by running instrumented code with a fake runtime.
/// </summary>
public sealed class LoopIterationTests
{
    private const string Source = """
        namespace Corpus;

        public class Loops
        {
            public int Simple(int n)
            {
                var sum = 0;
                for (var i = 0; i < n; i++)
                {
                    sum += Leaf(i);
                }

                return sum + Leaf(-1);
            }

            public int Nested(int a, int b)
            {
                var sum = 0;
                for (var i = 0; i < a; i++)
                {
                    sum += 1;
                    foreach (var j in Enumerable.Range(0, b))
                    {
                        sum += j;
                    }
                }

                var k = 0;
                while (k < 2)
                {
                    k++;
                }

                return sum;
            }

            public int BreakContinue(int n)
            {
                var count = 0;
                var i = 0;
                while (true)
                {
                    i++;
                    if (i == 2) continue;
                    if (i > n) { count += 100; break; }
                    count++;
                }

                return count;
            }

            public int DoWhile(int n)
            {
                var i = 0;
                do
                {
                    i++;
                } while (i < n);

                return i;
            }

            public int FromStart(int n)
            {
                while (true)
                {
                    if (n <= 0) return n;
                    n--;
                }
            }

            public int TryInLoop(int n)
            {
                var caught = 0;
                for (var i = 0; i < n; i++)
                {
                    try
                    {
                        if (i == 1) throw new InvalidOperationException();
                    }
                    catch (InvalidOperationException)
                    {
                        caught++;
                    }
                    finally
                    {
                        caught += 10;
                    }
                }

                return caught;
            }

            public Func<int, int> LambdaLoop() => n =>
            {
                var total = 0;
                for (var i = 0; i < n; i++)
                {
                    total += i;
                }

                return total;
            };

            public int CallInHead(int n)
            {
                var i = 0;
                while (Leaf(i) < n)
                {
                    i += 1;
                }

                return i;
            }

            public int NestedCalls(int a)
            {
                var sum = 0;
                for (var i = 0; i < a; i++)
                {
                    for (var j = 0; j < 1; j++)
                    {
                        sum += Leaf(j);
                    }

                    sum += Leaf(i + 10);
                }

                return sum + Leaf(100);
            }

            public int NoLoop(int x) => Leaf(x);

            public static int Leaf(int x) => x;
        }
        """;

    private static readonly string[] Lines = Source.Split('\n');

    private static (ProjectInstrumentationMap Map, LoadedCorpus Loaded, object Loops) Load(OptimizationLevel optimization)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Loops.cs"] = Source }, optimization);
        var result = IlEngineHarness.Instrument(corpus);
        var loaded = IlEngineHarness.Load(result);
        return (result.Map!, loaded, Activator.CreateInstance(loaded.Assembly.GetType("Corpus.Loops")!)!);
    }

    /// <summary>The statement that starts on the line that contains the text (the one in the first column if there are several).</summary>
    private static int StatementAt(ProjectInstrumentationMap map, string text)
    {
        var line = Array.FindIndex(Lines, candidate => candidate.Contains(text, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, text);
        return map.StatementMappings.FindIndex(statement => statement.Span.StartLine == line);
    }

    /// <summary>The source of the span of a statement (one line of it).</summary>
    private static string Excerpt(ProjectInstrumentationMap map, int statementId)
    {
        var span = map.StatementMappings[statementId].Span;
        var line = Lines[span.StartLine - 1].TrimEnd('\r');
        var end = span.EndLine == span.StartLine ? Math.Min(span.EndColumn - 1, line.Length) : line.Length;
        return line[(span.StartColumn - 1)..end];
    }

    /// <summary>The source of the head statement of the loop that directly encloses the statement on the line that contains the text. null outside loops.</summary>
    private static string? LoopHeadOf(ProjectInstrumentationMap map, string text)
    {
        var loopId = map.StatementMappings[StatementAt(map, text)].LoopId;
        return loopId < 0 ? null : Excerpt(map, map.LoopMappings[loopId].HeadStatementId);
    }

    private static void EnableEveryEntry(LoadedCorpus loaded, ProjectInstrumentationMap map)
        => loaded.NodeEntries.UnionWith(map.StatementMappings.Select(statement => statement.ExecutionNodeEntryStatementId).Where(entry => entry >= 0));

    private static List<string> LoopLog(LoadedCorpus loaded) => [.. loaded.NodeLog.Where(line => line.StartsWith("loop ", StringComparison.Ordinal))];

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldNameEachLoopByItsHeadStatement(OptimizationLevel optimization)
    {
        var (map, loaded, _) = Load(optimization);
        loaded.Dispose();

        // The head statement is the condition for for and while, in for foreach, and the start of the body for do
        Assert.Equal("i < n", LoopHeadOf(map, "sum += Leaf(i);"));
        Assert.Equal("in", LoopHeadOf(map, "sum += j;"));
        Assert.Equal("while (k < 2)", LoopHeadOf(map, "k++;"));
        Assert.Equal("i < a", LoopHeadOf(map, "sum += 1;"));
        Assert.NotNull(LoopHeadOf(map, "i++;"));
        Assert.NotNull(LoopHeadOf(map, "if (n <= 0) return n;"));
        Assert.Equal("i < n", LoopHeadOf(map, "total += i;"));
        Assert.Empty(map.LoopUnanalyzedEntryStatementIds);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldPutStatementsOutsideTheLoop_WhenTheyAreBeforeOrAfterIt(OptimizationLevel optimization)
    {
        var (map, loaded, _) = Load(optimization);
        loaded.Dispose();

        Assert.Null(LoopHeadOf(map, "var sum = 0;"));
        Assert.Null(LoopHeadOf(map, "return sum + Leaf(-1);"));
        Assert.Null(LoopHeadOf(map, "var k = 0;"));
        Assert.Null(LoopHeadOf(map, "=> Leaf(x);"));

        // A statement on the way to break does not belong to the cycle, but it is inside the loop
        Assert.NotNull(LoopHeadOf(map, "if (i > n) { count += 100; break; }"));
        // Statements of catch and finally inside the loop are also inside the loop
        Assert.Equal("i < n", LoopHeadOf(map, "caught++;"));
        Assert.Equal("i < n", LoopHeadOf(map, "caught += 10;"));

        // The initialization of for is outside the loop, and the head statement is inside its own loop
        var simple = map.StatementMappings[StatementAt(map, "sum += Leaf(i);")].LoopId;
        var forLine = StatementAt(map, "for (var i = 0; i < n; i++)");
        Assert.Equal("var i = 0", Excerpt(map, forLine));
        Assert.Equal(-1, map.StatementMappings[forLine].LoopId);
        Assert.Equal(simple, map.StatementMappings[map.LoopMappings[simple].HeadStatementId].LoopId);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Plan_ShouldLinkNestedLoopsToTheirParent_AndKeepLoopsOfAMethodTogether(OptimizationLevel optimization)
    {
        var (map, loaded, _) = Load(optimization);
        loaded.Dispose();

        var outer = map.StatementMappings[StatementAt(map, "sum += 1;")].LoopId;
        var inner = map.StatementMappings[StatementAt(map, "sum += j;")].LoopId;
        var sibling = map.StatementMappings[StatementAt(map, "k++;")].LoopId;

        Assert.Equal(-1, map.LoopMappings[outer].ParentLoopId);
        Assert.Equal(outer, map.LoopMappings[inner].ParentLoopId);
        Assert.Equal(-1, map.LoopMappings[sibling].ParentLoopId);
        // Loops of the same method are listed consecutively, with the inner right after the outer
        Assert.Equal([outer, outer + 1, outer + 2], [outer, inner, sibling]);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldAdvanceOncePerPassOfTheHead_IncludingTheFinalEvaluation(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        loaded.NodeEntries.Add(map.StatementMappings[StatementAt(map, "sum += Leaf(i);")].ExecutionNodeEntryStatementId);

        Assert.Equal(2, loaded.Invoke("Corpus.Loops", "Simple", loops, 3));

        // 3 iterations + the last evaluation that decides to leave (the 4th)
        Assert.Equal(["loop 1 0/1 1 [0]", "loop 1 0/1 2 [0]", "loop 1 0/1 3 [0]", "loop 1 0/1 4 [0]"], LoopLog(loaded));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldResetInnerLoops_WhenTheOuterHeadPasses(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        loaded.NodeEntries.Add(map.StatementMappings[StatementAt(map, "sum += 1;")].ExecutionNodeEntryStatementId);

        Assert.Equal(4, loaded.Invoke("Corpus.Loops", "Nested", loops, 2, 2));

        Assert.Equal(
            [
                "loop 1 0/3 1 [1]", "loop 1 1/3 1 [0]", "loop 1 1/3 2 [0]", "loop 1 1/3 3 [0]",
                // When the outer advances, the inner counts again from 1
                "loop 1 0/3 2 [1]", "loop 1 1/3 1 [0]", "loop 1 1/3 2 [0]", "loop 1 1/3 3 [0]",
                "loop 1 0/3 3 [1]",
                // Loops side by side at the same depth have separate slots
                "loop 1 2/3 1 [0]", "loop 1 2/3 2 [0]", "loop 1 2/3 3 [0]",
            ],
            LoopLog(loaded));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldCountEveryShapeOfLoop(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEveryEntry(loaded, map);

        // while (true): with continue or break, the number of times the head was passed (i = 1, 2, 3, 4)
        Assert.Equal(102, loaded.Invoke("Corpus.Loops", "BreakContinue", loops, 3));
        Assert.Equal(4, LoopLog(loaded).Count);
        loaded.ClearNodeLog();

        // do-while: the number of times the body was passed
        Assert.Equal(3, loaded.Invoke("Corpus.Loops", "DoWhile", loops, 3));
        Assert.Equal(3, LoopLog(loaded).Count);
        loaded.ClearNodeLog();

        // A loop that begins at the start of the method: the wrapper entry is not passed at every iteration, and the head is
        Assert.Equal(0, loaded.Invoke("Corpus.Loops", "FromStart", loops, 2));
        Assert.Equal(3, LoopLog(loaded).Count);
        Assert.Single(loaded.NodeLog, line => line.StartsWith("enter ", StringComparison.Ordinal));
        loaded.ClearNodeLog();

        // Even when an exception is caught inside the loop, iterations stay the number of head passes
        Assert.Equal(31, loaded.Invoke("Corpus.Loops", "TryInLoop", loops, 3));
        Assert.Equal(4, LoopLog(loaded).Count);
        loaded.ClearNodeLog();

        // A loop inside a lambda is counted in the slots of the lambda's node
        var lambda = (Func<int, int>)loaded.Invoke("Corpus.Loops", "LambdaLoop", loops)!;
        loaded.ClearNodeLog();
        Assert.Equal(1, lambda(2));
        Assert.Equal(3, LoopLog(loaded).Count);
        Assert.All(LoopLog(loaded), line => Assert.Contains(" 0/1 ", line, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldTellTheCurrentLoop_BeforeEachStatement(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;
        EnableEveryEntry(loaded, map);
        var leaf = map.StatementMappings[StatementAt(map, "=> x;")].ExecutionNodeEntryStatementId;
        int LoopOf(string text) => map.StatementMappings[StatementAt(map, text)].LoopId;

        // Called from a statement in the body, it is the loop that encloses that statement. Called from a statement after leaving the loop, it is outside loops (-1)
        var simple = LoopOf("sum += Leaf(i);");
        Assert.Equal(2, loaded.Invoke("Corpus.Loops", "Simple", loops, 3));
        Assert.Equal([$"{leaf} in {simple}", $"{leaf} in {simple}", $"{leaf} in {simple}", $"{leaf} in -1"], loaded.ChildLog);
        loaded.ClearChildLog();

        // Called from the head statement (the condition), it is that loop (also for the last evaluation that decides to leave). It gets the head statement mark
        var head = LoopOf("i += 1;");
        Assert.Equal(1, loaded.Invoke("Corpus.Loops", "CallInHead", loops, 1));
        Assert.Equal([$"{leaf} in {head} head", $"{leaf} in {head} head"], loaded.ChildLog);
        loaded.ClearChildLog();

        // A statement after leaving the inner loop goes back to the outer loop
        var inner = LoopOf("sum += Leaf(j);");
        var outer = LoopOf("sum += Leaf(i + 10);");
        Assert.NotEqual(inner, outer);
        Assert.Equal(110, loaded.Invoke("Corpus.Loops", "NestedCalls", loops, 1));
        Assert.Equal([$"{leaf} in {inner}", $"{leaf} in {outer}", $"{leaf} in -1"], loaded.ChildLog);
        loaded.ClearChildLog();

        // A method without loops does not write the current loop
        Assert.Equal(5, loaded.Invoke("Corpus.Loops", "NoLoop", loops, 5));
        Assert.Equal([$"{leaf} in -1"], loaded.ChildLog);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Weave_ShouldNotCount_WhenTheCallHasNoNode(OptimizationLevel optimization)
    {
        var (map, loaded, loops) = Load(optimization);
        using var _ = loaded;

        // A call that does not become a node (a method without a Tracepoint) does not count loops
        Assert.Equal(4, loaded.Invoke("Corpus.Loops", "Nested", loops, 2, 2));
        Assert.Empty(loaded.NodeLog);

        // When only the callee is a node, the loops of the caller are not counted
        loaded.NodeEntries.Add(map.StatementMappings[StatementAt(map, "=> x;")].ExecutionNodeEntryStatementId);
        Assert.Equal(2, loaded.Invoke("Corpus.Loops", "Simple", loops, 3));
        Assert.Empty(LoopLog(loaded));
    }
}
