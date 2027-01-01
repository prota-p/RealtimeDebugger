using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Tests.Fixtures.UI;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Observation;
using static RealtimeDebugger.Tests.Benchmarks.UI.UiDataFlowBenchmarkHarness;

namespace RealtimeDebugger.Tests.Benchmarks.UI;

/// <summary>Measures the time and allocation of the syntax coloring of Code (how to run it is the same as <see cref="UiDataFlowBenchmarks"/>).</summary>
public sealed class UiDataFlowSyntaxBenchmarks
{
    /// <summary>
    /// Syntax coloring of Code: tokenizing the file once (only when the file is opened or its content changes), and 60 visible lines that split segments by those tokens
    /// (every render; compared with <c>code-projection range (60 lines)</c> without tokens).
    /// </summary>
    [Fact(Explicit = true)]
    public void SourceSyntax_ShouldBeMeasured()
    {
        var map = BuildMap();
        var store = new ObservationRunStore();
        store.ApplyRegistration(Registration(map));
        store.ApplyTick(TickAt(map, tickSeq: 1, hotFileCount: FileCount), _ => ProjectSourceSnapshot.Unknown);
        var run = store.FindRun(RunId)!;
        var project = run.FindProject(BuildId)!;

        var sourceLines = Enumerable.Range(1, LinesPerFile).Select(line => $"        var value{line} = Compute(\"item {line}\", {line}); // note {line}").ToList();
        var lex = Measure($"source-syntax lex ({LinesPerFile} lines)", () => SourceSyntax.For("Bench.cs", sourceLines));
        var syntax = SourceSyntax.For("Bench.cs", sourceLines);
        var reuse = Measure($"source-syntax reuse ({LinesPerFile} lines, same)", () => SourceSyntax.For("Bench.cs", sourceLines, syntax));
        var plain = Measure("code-projection range (60 lines, no syntax)", () => CodeProjectionLines.Range(project, run.TickSeq, fileIndex: 0, sourceLines, startLine: 901, count: 60));
        var colored = Measure("code-projection range (60 lines, syntax)", () => CodeProjectionLines.Range(project, run.TickSeq, fileIndex: 0, sourceLines, startLine: 901, count: 60, syntax: syntax));

        Report([lex, reuse, plain, colored]);
    }
}
