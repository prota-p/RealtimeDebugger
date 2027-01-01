using System.Reflection;
using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;
using RealtimeDebugger.Transformation.Public;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Verifies the method wrapper (the entry and exit of an Execution Node) by running instrumented code with a fake runtime:
/// parent and child in nesting, going through the exit whichever way it leaves, passing straight through when no node is made, and the range that is wrapped.
/// </summary>
public sealed class ExecutionNodeWrapTests
{
    private const string Source = """
        namespace Corpus;

        public class Nodes
        {
            public int Outer(int x)
            {
                var y = Inner(x);
                return y + Leaf(y);
            }

            public int Inner(int x)
            {
                if (x < 0)
                {
                    throw new InvalidOperationException("negative");
                }

                return x + 1;
            }

            public static int Leaf(int x) => x * 2;

            public int Catches(int x)
            {
                try
                {
                    return Inner(x);
                }
                catch (InvalidOperationException)
                {
                    return -1;
                }
            }

            public void EarlyReturn(int x)
            {
                if (x > 0)
                {
                    return;
                }

                Leaf(x);
            }

            public int LoopFromStart(int n)
            {
                while (true)
                {
                    if (n <= 0) return n;
                    n--;
                }
            }

            public int Recursion(int n) => n <= 0 ? 0 : 1 + Recursion(n - 1);

            public Func<int, int> Lambda() => v => Leaf(v) + 1;

            public int LocalFunction(int x)
            {
                return Twice(x);

                int Twice(int v) => v * 2;
            }

            public async Task<int> AsyncMethod(int x)
            {
                await Task.Yield();
                return Inner(x);
            }

            public IEnumerable<int> Iterator()
            {
                yield return Leaf(1);
                yield return Leaf(2);
            }

            public int Consume()
            {
                var sum = 0;
                foreach (var item in Iterator())
                {
                    sum += item;
                }

                return sum;
            }

            public async Task<int> AsyncOuter(Task gate)
            {
                var before = Leaf(1);
                var inner = await AsyncInner(gate);
                return before + inner;
            }

            public async Task<int> AsyncInner(Task gate)
            {
                await gate;
                return Leaf(10);
            }

            public async IAsyncEnumerable<int> AsyncIterator()
            {
                yield return Leaf(3);
                await Task.Delay(1);
                yield return Leaf(4);
            }

            public async Task<int> ConsumeAsync()
            {
                var sum = 0;
                await foreach (var item in AsyncIterator())
                {
                    sum += item;
                }

                return sum;
            }

            public T Generic<T>(T value) => GenericIterator(value).First();

            private IEnumerable<T> GenericIterator<T>(T value)
            {
                yield return value;
            }
        }

        public class NodeBase
        {
            public int BaseValue;

            public NodeBase(int value)
            {
                BaseValue = value;
            }
        }

        public class NodeCtor : NodeBase
        {
            public int Initialized = Nodes.Leaf(7);

            public int Value;

            public NodeCtor(int value)
                : base(Nodes.Leaf(value))
            {
                Value = Nodes.Leaf(value);
            }
        }

        public struct NodeStruct
        {
            public int Value;

            public NodeStruct(int value)
            {
                Value = Nodes.Leaf(value);
            }
        }
        """;

    private static readonly string[] Lines = Source.Split('\n');

    private static (AssemblyInstrumentationResult Result, LoadedCorpus Loaded, object Nodes) Load(OptimizationLevel optimization)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Nodes.cs"] = Source }, optimization);
        var result = IlEngineHarness.Instrument(corpus);
        var loaded = IlEngineHarness.Load(result);
        return (result, loaded, Activator.CreateInstance(loaded.Assembly.GetType("Corpus.Nodes")!)!);
    }

    /// <summary>The entry statement of the statement on the line that contains the text (-1 for code that does not become a node).</summary>
    private static int EntryOf(ProjectInstrumentationMap map, string text)
    {
        var line = Array.FindIndex(Lines, candidate => candidate.Contains(text, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, text);
        return map.StatementMappings.First(statement => statement.Span.StartLine == line).ExecutionNodeEntryStatementId;
    }

    private static void EnableEveryEntry(LoadedCorpus loaded, ProjectInstrumentationMap map)
        => loaded.NodeEntries.UnionWith(map.StatementMappings.Select(statement => statement.ExecutionNodeEntryStatementId).Where(entry => entry >= 0));

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldNestNodesByCall_AndRestoreTheCallerNodeOnExit(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (outer, inner, leaf) = (EntryOf(map, "var y = Inner(x);"), EntryOf(map, "if (x < 0)"), EntryOf(map, "=> x * 2;"));

        Assert.Equal(6, loaded.Invoke("Corpus.Nodes", "Outer", nodes, 1));

        Assert.Equal(
            [$"enter {outer} 1 0", $"enter {inner} 2 1", "exit 2", $"enter {leaf} 3 1", "exit 3", "exit 1"],
            loaded.NodeLog);
        Assert.Equal(0, loaded.CurrentNode);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldExitTheNode_WhenTheMethodThrows(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (catches, inner) = (EntryOf(map, "return Inner(x);"), EntryOf(map, "if (x < 0)"));

        // The callee throws and the caller catches: the node that threw exits, and execution continues after returning to the node that caught
        Assert.Equal(-1, loaded.Invoke("Corpus.Nodes", "Catches", nodes, -5));
        Assert.Equal([$"enter {catches} 1 0", $"enter {inner} 2 1", "exit 2", "exit 1"], loaded.NodeLog);

        // Nobody catches: the exception reaches the caller as it is, and no current node remains
        loaded.ClearNodeLog();
        var thrown = Assert.Throws<TargetInvocationException>(() => loaded.Invoke("Corpus.Nodes", "Inner", nodes, -5));
        Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal([$"enter {inner} 3 0", "exit 3"], loaded.NodeLog);
        Assert.Equal(0, loaded.CurrentNode);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldEnterAndExitOncePerCall_ForEarlyReturnLoopAndRecursion(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var recursion = EntryOf(map, "1 + Recursion(n - 1)");

        loaded.Invoke("Corpus.Nodes", "EarlyReturn", nodes, 1);
        loaded.Invoke("Corpus.Nodes", "EarlyReturn", nodes, 0);
        // A loop that goes back to the start of the method: it does not go through the entry at every iteration
        Assert.Equal(0, loaded.Invoke("Corpus.Nodes", "LoopFromStart", nodes, 3));
        var loopEntry = EntryOf(map, "if (n <= 0) return n;");
        Assert.Equal(1, loaded.NodeLog.Count(line => line.StartsWith($"enter {loopEntry} ", StringComparison.Ordinal)));
        loaded.ClearNodeLog();

        // In recursion, one call is one node
        Assert.Equal(2, loaded.Invoke("Corpus.Nodes", "Recursion", nodes, 2));
        Assert.Equal(
            [$"enter {recursion} 5 0", $"enter {recursion} 6 5", $"enter {recursion} 7 6", "exit 7", "exit 6", "exit 5"],
            loaded.NodeLog);
        Assert.Equal(0, loaded.CurrentNode);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldPassThrough_WhenTheMethodIsNotAnEntry(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        var inner = EntryOf(map, "if (x < 0)");

        // No method is made a node: nothing is recorded, and the result is the same
        Assert.Equal(6, loaded.Invoke("Corpus.Nodes", "Outer", nodes, 1));
        Assert.Empty(loaded.NodeLog);

        // Only the callee is a node: a caller that is not a node does not become the parent (the callee is a node without a parent)
        loaded.NodeEntries.Add(inner);
        Assert.Equal(6, loaded.Invoke("Corpus.Nodes", "Outer", nodes, 1));
        Assert.Equal([$"enter {inner} 1 0", "exit 1"], loaded.NodeLog);
        Assert.Equal(0, loaded.CurrentNode);
    }

    [Fact]
    public void Plan_ShouldGiveEveryStatementOfAMethodTheSameEntry_TheFirstStatement()
    {
        var (result, loaded, _) = Load(OptimizationLevel.Debug);
        loaded.Dispose();
        var map = result.Map!;

        var outer = EntryOf(map, "var y = Inner(x);");
        Assert.Equal(outer, EntryOf(map, "return y + Leaf(y);"));
        // The entry is the first statement of the method (the opening brace in a Debug build), and it points at itself
        Assert.Equal(outer, map.StatementMappings[outer].ExecutionNodeEntryStatementId);
        Assert.Equal(
            map.StatementMappings.Where(statement => statement.ExecutionNodeEntryStatementId == outer).Min(statement => statement.Span.StartLine),
            map.StatementMappings[outer].Span.StartLine);

        // Lambdas and local functions are separate nodes from the method they are written in (because they run when called)
        Assert.NotEqual(-1, EntryOf(map, "v => Leaf(v) + 1"));
        Assert.NotEqual(EntryOf(map, "return Twice(x);"), EntryOf(map, "int Twice(int v)"));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldMakeLambdaAndLocalFunctionTheirOwnNodes(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (localFunction, twice) = (EntryOf(map, "return Twice(x);"), EntryOf(map, "int Twice(int v)"));

        Assert.Equal(8, loaded.Invoke("Corpus.Nodes", "LocalFunction", nodes, 4));

        Assert.Equal([$"enter {localFunction} 1 0", $"enter {twice} 2 1", "exit 2", "exit 1"], loaded.NodeLog);
    }

    /// <summary>An iterator is the same node across resumes. Its parent is where it was first driven; it becomes the current node at every resume, and at a yield the current node goes back to the caller's.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldKeepOneNodeAcrossResumes_ForIterator(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (consume, iterator, leaf) = (EntryOf(map, "var sum = 0;"), EntryOf(map, "yield return Leaf(1);"), EntryOf(map, "=> x * 2;"));

        Assert.Equal(6, loaded.Invoke("Corpus.Nodes", "Consume", nodes));

        Assert.Equal(
            [
                $"enter {consume} 1 0",
                $"enter {iterator} 2 1", $"enter {leaf} 3 2", "exit 3", "exit 2",
                "resume 2 1", $"enter {leaf} 4 2", "exit 4", "exit 2",
                "resume 2 1", "exit 2",
                "exit 1",
            ],
            // The iterations of the driving foreach ("loop …") are not checked here
            loaded.NodeLog.Where(line => !line.StartsWith("loop ", StringComparison.Ordinal)));
        Assert.Equal(0, loaded.CurrentNode);
        // All statements of a state machine point at the same entry statement
        Assert.Equal(iterator, EntryOf(map, "yield return Leaf(2);"));
    }

    /// <summary>async goes back to the caller's node every time it leaves at an await, and back to its own node at a resume (driven from another place). Calls after the await also become children of its own node.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldRestoreOwnNodeOnResume_ForAsyncMethods(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (outer, inner, leaf) = (EntryOf(map, "var before = Leaf(1);"), EntryOf(map, "await gate;"), EntryOf(map, "=> x * 2;"));
        var gate = new TaskCompletionSource();

        var task = loaded.Assembly.GetType("Corpus.Nodes")!.GetMethod("AsyncOuter")!.Invoke(nodes, [gate.Task]);

        // Until the await is entered: the inner is a child of the outer, both leave at the await, and no current node remains
        Assert.Equal(
            [$"enter {outer} 1 0", $"enter {leaf} 2 1", "exit 2", $"enter {inner} 3 1", "exit 3", "exit 1"],
            loaded.NodeLog);
        Assert.Equal(0, loaded.CurrentNode);

        loaded.ClearNodeLog();
        gate.SetResult();
        Assert.Equal(22, LoadedCorpus.Complete(task));

        // Resume: the inner goes back to node 3 and then calls Leaf (the parent is 3). The outer also goes back to node 1. The order they are driven depends on the scheduler, so the order is not checked
        Assert.Contains(loaded.NodeLog, line => line.StartsWith("resume 3 ", StringComparison.Ordinal));
        Assert.Contains($"enter {leaf} 4 3", loaded.NodeLog);
        Assert.Contains(loaded.NodeLog, line => line.StartsWith("resume 1 ", StringComparison.Ordinal));
        Assert.DoesNotContain(loaded.NodeLog, line => line.StartsWith($"enter {outer} ", StringComparison.Ordinal) || line.StartsWith($"enter {inner} ", StringComparison.Ordinal));
        Assert.Equal(0, loaded.CurrentNode);
    }

    /// <summary>When a Tracepoint is placed later on a running state machine, it becomes a node at the next resume (its parent is where that resume was driven).</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldCreateTheNodeOnNextResume_WhenEntryIsEnabledWhileRunning(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        var iterator = EntryOf(map, "yield return Leaf(1);");
        var enumerator = ((System.Collections.IEnumerable)loaded.Assembly.GetType("Corpus.Nodes")!.GetMethod("Iterator")!.Invoke(nodes, [])!).GetEnumerator();

        Assert.True(enumerator.MoveNext());
        Assert.Empty(loaded.NodeLog);

        loaded.NodeEntries.Add(iterator);
        Assert.True(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());

        Assert.Equal([$"enter {iterator} 1 0", "exit 1", "resume 1 0", "exit 1"], loaded.NodeLog);
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldKeepOneNode_ForAsyncIteratorAndGenericIterator(OptimizationLevel optimization)
    {
        var (result, loaded, nodes) = Load(optimization);
        using var _ = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (asyncIterator, genericIterator) = (EntryOf(map, "yield return Leaf(3);"), EntryOf(map, "yield return value;"));

        Assert.Equal(14, loaded.Invoke("Corpus.Nodes", "ConsumeAsync", nodes));
        // An async iterator has one node (it goes back to the same node across yields and awaits)
        Assert.Single(loaded.NodeLog, line => line.StartsWith($"enter {asyncIterator} ", StringComparison.Ordinal));
        Assert.Equal(0, loaded.CurrentNode);

        // A state machine with type arguments (its fields are referenced by the closed type) can also be loaded and runs
        loaded.ClearNodeLog();
        var generic = loaded.Assembly.GetType("Corpus.Nodes")!.GetMethod("Generic")!.MakeGenericMethod(typeof(string));
        Assert.Equal("a", generic.Invoke(nodes, ["a"]));
        Assert.Single(loaded.NodeLog, line => line.StartsWith($"enter {genericIterator} ", StringComparison.Ordinal));
    }

    /// <summary>For the ctor of a class, only what comes after the base call is a node. Methods called from initializers and base arguments are attached to the outside (no node here). For the ctor of a struct, the whole is a node.</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldWrapConstructorBodyAfterBaseCall(OptimizationLevel optimization)
    {
        var (result, loaded, _) = Load(optimization);
        using var loadedScope = loaded;
        var map = result.Map!;
        EnableEveryEntry(loaded, map);
        var (ctor, baseCtor, leaf) = (EntryOf(map, "Value = Nodes.Leaf(value);"), EntryOf(map, "BaseValue = value;"), EntryOf(map, "=> x * 2;"));

        Assert.Equal(-1, EntryOf(map, "public int Initialized = Nodes.Leaf(7);"));
        Assert.Equal(-1, EntryOf(map, ": base(Nodes.Leaf(value))"));

        var created = Activator.CreateInstance(loaded.Assembly.GetType("Corpus.NodeCtor")!, 2)!;

        Assert.Equal(
            [
                $"enter {leaf} 1 0", "exit 1",               // initializer
                $"enter {leaf} 2 0", "exit 2",               // argument of base
                $"enter {baseCtor} 3 0", "exit 3",           // body of the base ctor
                $"enter {ctor} 4 0", $"enter {leaf} 5 4", "exit 5", "exit 4",
            ],
            loaded.NodeLog);
        Assert.Equal(4, created.GetType().GetField("Value")!.GetValue(created));
        Assert.Equal(0, loaded.CurrentNode);

        loaded.ClearNodeLog();
        var structCtor = map.StatementMappings.Last(statement => Lines[statement.Span.StartLine - 1].Contains("Value = Nodes.Leaf(value);", StringComparison.Ordinal)).ExecutionNodeEntryStatementId;
        Activator.CreateInstance(loaded.Assembly.GetType("Corpus.NodeStruct")!, 3);
        Assert.Equal([$"enter {structCtor} 6 0", $"enter {leaf} 7 6", "exit 7", "exit 6"], loaded.NodeLog);
    }
}
