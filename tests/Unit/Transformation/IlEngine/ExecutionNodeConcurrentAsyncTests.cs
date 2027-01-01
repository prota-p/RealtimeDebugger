using Microsoft.CodeAnalysis;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Tests.Fixtures.Transformation;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Verifies the wrapper of async that waits concurrently (<c>Task.WhenAll</c>) by running instrumented code with a fake runtime.
/// The forms that wait in order and those of a single state machine are in <see cref="ExecutionNodeWrapTests"/>.
/// </summary>
public sealed class ExecutionNodeConcurrentAsyncTests
{
    private const string Source = """
        namespace Corpus;

        public class Concurrent
        {
            public async Task<int> AsyncParallel(Task gateA, Task gateB)
            {
                var a = Branch(gateA, 100);
                var b = Branch(gateB, 200);
                var results = await Task.WhenAll(a, b);
                return results[0] + results[1];
            }

            public async Task<int> Branch(Task gate, int value)
            {
                await gate.ConfigureAwait(false);
                return Leaf(value);
            }

            public static int Leaf(int x) => x * 2;
        }
        """;

    private static readonly string[] Lines = Source.Split('\n');

    /// <summary>The entry statement of the statement on the line that contains the text.</summary>
    private static int EntryOf(ProjectInstrumentationMap map, string text)
    {
        var line = Array.FindIndex(Lines, candidate => candidate.Contains(text, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, text);
        return map.StatementMappings.First(statement => statement.Span.StartLine == line).ExecutionNodeEntryStatementId;
    }

    /// <summary>The two branches are separate nodes, and both are children of the caller. Calls after a resume become children of their own branch (they are not attached to the other branch).</summary>
    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Wrap_ShouldParentCallsToTheirOwnBranch_ForConcurrentAsyncMethods(OptimizationLevel optimization)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Concurrent.cs"] = Source }, optimization);
        var result = IlEngineHarness.Instrument(corpus);
        using var loaded = IlEngineHarness.Load(result);
        var type = loaded.Assembly.GetType("Corpus.Concurrent")!;
        var map = result.Map!;
        loaded.NodeEntries.UnionWith(map.StatementMappings.Select(statement => statement.ExecutionNodeEntryStatementId).Where(entry => entry >= 0));
        var (parallel, branch, leaf) = (EntryOf(map, "var a = Branch(gateA, 100);"), EntryOf(map, "await gate.ConfigureAwait(false);"), EntryOf(map, "=> x * 2;"));
        var (gateA, gateB) = (new TaskCompletionSource(), new TaskCompletionSource());

        var task = type.GetMethod("AsyncParallel")!.Invoke(Activator.CreateInstance(type), [gateA.Task, gateB.Task]);

        Assert.Equal(
            [$"enter {parallel} 1 0", $"enter {branch} 2 1", "exit 2", $"enter {branch} 3 1", "exit 3", "exit 1"],
            loaded.NodeLog);

        // Resumes the branch started later first
        loaded.ClearNodeLog();
        gateB.SetResult();
        gateA.SetResult();
        Assert.Equal(600, LoadedCorpus.Complete(task));

        // Leaf is called once per branch, as a child of its own branch (2 and 3). The node numbers depend on the order of resumes, so they are not checked
        var leafCalls = loaded.NodeLog.Where(line => line.StartsWith($"enter {leaf} ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, leafCalls.Count);
        Assert.Contains(leafCalls, line => line.EndsWith(" 2", StringComparison.Ordinal));
        Assert.Contains(leafCalls, line => line.EndsWith(" 3", StringComparison.Ordinal));
        Assert.DoesNotContain(
            loaded.NodeLog,
            line => line.StartsWith($"enter {branch} ", StringComparison.Ordinal) || line.StartsWith($"enter {parallel} ", StringComparison.Ordinal));
        Assert.Equal(0, loaded.CurrentNode);
    }
}
