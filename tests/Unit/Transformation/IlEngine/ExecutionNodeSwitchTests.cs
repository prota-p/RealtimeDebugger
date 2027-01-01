using Microsoft.CodeAnalysis;
using RealtimeDebugger.Tests.Fixtures.Transformation;

namespace RealtimeDebugger.Tests.Unit.Transformation.IlEngine;

/// <summary>
/// Instrumentation without the Execution Node wrapper (<c>RtdbExecutionNodes=false</c> of MSBuild): no statement has a node entry,
/// and no node is created when it runs. The forms of the wrapper are in <see cref="ExecutionNodeWrapTests"/>.
/// </summary>
public sealed class ExecutionNodeSwitchTests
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

            public int Inner(int x) => x + 1;

            public static int Leaf(int x) => x * 2;

            public async Task<int> OuterAsync(int x)
            {
                await Task.Yield();
                return Outer(x);
            }
        }
        """;

    [Theory]
    [InlineData(OptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.Release)]
    public void Instrument_ShouldNotWrapAnyMethod_WhenExecutionNodesAreOff(OptimizationLevel optimization)
    {
        var corpus = IlEngineHarness.Compile(new Dictionary<string, string> { ["Nodes.cs"] = Source }, optimization);
        var wrapped = IlEngineHarness.Instrument(corpus);
        var plain = IlEngineHarness.Instrument(corpus.Assembly, corpus.Pdb, corpus, executionNodes: false);

        // The statements and numbers are the same as in the instrumentation with the wrapper; only the node entry is missing (-1 = code that does not become a node)
        Assert.Contains(wrapped.Map!.StatementMappings, statement => statement.ExecutionNodeEntryStatementId >= 0);
        Assert.Equal(
            wrapped.Map.StatementMappings.Select(statement => (statement.Span.StartLine, statement.Span.StartColumn, statement.Span.EndLine, statement.Span.EndColumn)),
            plain.Map!.StatementMappings.Select(statement => (statement.Span.StartLine, statement.Span.StartColumn, statement.Span.EndLine, statement.Span.EndColumn)));
        Assert.All(plain.Map.StatementMappings, statement => Assert.Equal(-1, statement.ExecutionNodeEntryStatementId));

        // Whichever statement is made an entry, no node is created. The results are the same (synchronous and state machine)
        using var loaded = IlEngineHarness.Load(plain);
        loaded.NodeEntries.UnionWith(Enumerable.Range(0, plain.Map.StatementMappings.Count));
        var nodes = Activator.CreateInstance(loaded.Assembly.GetType("Corpus.Nodes")!)!;

        Assert.Equal(6, loaded.Invoke("Corpus.Nodes", "Outer", nodes, 1));
        Assert.Equal(6, LoadedCorpus.Complete(loaded.Invoke("Corpus.Nodes", "OuterAsync", nodes, 1)));
        Assert.Empty(loaded.NodeLog);
        Assert.Equal(0, loaded.CurrentNode);
    }
}
