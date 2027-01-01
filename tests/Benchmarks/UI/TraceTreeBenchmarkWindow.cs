using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using System.Diagnostics;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Benchmarks.UI;

/// <summary>The window for the benchmark of the Trace Log tree (used by <see cref="UiDataFlowBenchmarks"/>).</summary>
internal static class TraceTreeBenchmarkWindow
{
    /// <summary>
    /// The window of the tree. Under one root node, one node per tick (2 hits) and one child node of it (2 hits).
    /// Adjacent nodes have different entry statements so that they are not folded (the form with the most rows). The nodes are in number order (parents first).
    /// </summary>
    public static (IReadOnlyList<TraceLogSource> Window, IReadOnlyList<ExecutionNodeEntry> Nodes) Build(
        Guid runId, Guid buildId, RunProjectState project, int ticks, int hitsPerTick, int statementsPerFile)
    {
        var nodes = new List<ExecutionNodeEntry>(1 + (ticks * 2)) { new(buildId, 1, 0, 0, 1) };
        var records = new TraceTickRecord[ticks];
        for (var i = 0; i < records.Length; i++)
        {
            var tick = (ulong)i + 1;
            var at = DateTimeOffset.UnixEpoch.AddMilliseconds(tick * 100);
            long outer = 2 + (i * 2);
            var inner = outer + 1;
            var entry = (i % 2) * statementsPerFile;
            nodes.Add(new ExecutionNodeEntry(buildId, outer, 1, entry, 1));
            nodes.Add(new ExecutionNodeEntry(buildId, inner, outer, entry + 10, 1));
            var hits = new TraceHitEntry[hitsPerTick];
            for (var h = 0; h < hits.Length; h++)
            {
                hits[h] = new TraceHitEntry(buildId, entry + h, 1, at, [new VariableNode("x", "System.Int32", "1", VariableKind.Primitive, [])], h < 2 ? outer : inner, Seq: TraceEventNumbering.SeqOf(tick, h));
            }

            records[i] = new TraceTickRecord(tick, at, hits, []);
        }

        return ([new TraceLogSource(runId, project, new TraceTickHistory(1, (ulong)ticks, records, retainedFromTickSeq: 1, latestObservedTickSeq: (ulong)ticks))], nodes);
    }
}
