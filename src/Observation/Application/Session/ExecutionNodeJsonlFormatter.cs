using System.Text.Json;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The single owner of the schema knowledge of the Execution Node files directly under a run (the chunks in `execution-nodes/` of the session, and `execution-nodes.jsonl` of a Recording).</summary>
/// <remarks>
/// Nodes are common to the run (the numbers are one sequence per run, and a parent may be a node of another project), so they are written directly under the run, not in the trace-log of a project.
/// There are 3 kinds of rows: meta, the first; node, one row = one node; and lost, which counts discarded nodes (the same shape as the lost rows of trace-log; <see cref="TraceLogJsonlFormatter.FormatLost"/>).
/// node rows have no tick: a node represents the call relationship between hits, and the hits inside have the time.
/// </remarks>
internal static class ExecutionNodeJsonlFormatter
{
    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.Options;

    /// <summary>First row of a node file (which run the nodes are of).</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Meta"/>).</param>
    /// <param name="RunId">Run of the nodes. Node numbers are unique within this run.</param>
    /// <param name="ProcessId">Process id of the debuggee. The field is absent for a run whose pid cannot be read (WebAssembly).</param>
    /// <param name="TickRange">The file has the nodes pointed to by the hits in this tick range ([first, last]), together with their ancestors.</param>
    /// <param name="StartedAt">Real time when the session chunk was started. The field is absent in a Recording.</param>
    [Governance.ExternalShape]
    private sealed record NodeFileMetaRecord(TraceLogLineType Type, Guid RunId, int? ProcessId, IReadOnlyList<ulong> TickRange, DateTimeOffset? StartedAt);

    /// <summary>node row (one <see cref="ExecutionNodeEntry"/> = one call of a method that has a Tracepoint). Following `node` of hits and `parent` of nodes gives the Execution Tree.</summary>
    /// <remarks>The row of a parent comes before its children. In the same file, there is only one row with the same number.</remarks>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Node"/>).</param>
    /// <param name="Node"><see cref="ExecutionNodeEntry.NodeId"/>.</param>
    /// <param name="Parent"><see cref="ExecutionNodeEntry.ParentNodeId"/>. The field is absent without a parent. The row of the parent may be missing (a discarded node).</param>
    /// <param name="Project">Key of the project of the method that became the node. The field is absent for a project without a key.</param>
    /// <param name="BuildId">Build of the method that became the node. Look up <paramref name="StmtId"/> in the Instrumentation Map of this build.</param>
    /// <param name="StmtId"><see cref="ExecutionNodeEntry.EntryStatementId"/>.</param>
    /// <param name="File">File of the entry statement (relative path within the project, separated by `/`). Empty if it cannot be looked up in the Map.</param>
    /// <param name="Line">Start line of the entry statement.</param>
    /// <param name="Method">Name of the method that became the node. Empty if it cannot be looked up in the Map.</param>
    /// <param name="Thread"><see cref="ExecutionNodeEntry.ThreadId"/>.</param>
    /// <param name="Iteration"><see cref="ExecutionNodeEntry.Iteration"/>. Only iteration nodes have it (<paramref name="StmtId"/>, <paramref name="File"/>, and <paramref name="Line"/> are of the head statement of the loop). The field is absent for method nodes.</param>
    [Governance.ExternalShape]
    private sealed record NodeRecord(TraceLogLineType Type, long Node, long? Parent, string? Project, Guid BuildId, int StmtId, string File, int Line, string Method, int Thread, long? Iteration = null);

    /// <param name="startedAt">Real time when the session chunk was started. null for a Recording (the field is omitted).</param>
    public static string FormatMeta(Guid runId, int? processId, ulong fromTick, ulong toTickInclusive, DateTimeOffset? startedAt)
        => Serialize(new NodeFileMetaRecord(TraceLogLineType.Meta, runId, processId, [fromTick, toTickInclusive], startedAt));

    /// <summary>Makes one node into a node row. <paramref name="map"/> is the Map of the node's project (null if unknown, and the position fields become empty).</summary>
    public static string FormatNode(ProjectInstrumentationMap? map, ExecutionNodeEntry node)
    {
        var (file, line, method) = map == null ? (string.Empty, 0, string.Empty) : TraceLogJsonlFormatter.ResolvePosition(map, node.EntryStatementId);
        var key = map is { ProjectStableKey.Length: > 0 } ? map.ProjectStableKey : null;
        return Serialize(new NodeRecord(
            TraceLogLineType.Node, node.NodeId, node.ParentNodeId == 0 ? null : node.ParentNodeId, key, node.BuildId, node.EntryStatementId, file, line, method, node.ThreadId,
            node.Iteration == 0 ? null : node.Iteration));
    }

    /// <summary>Result of reading one row of a node file.</summary>
    internal abstract record NodeFileLine;

    internal sealed record NodeFileMetaLine(Guid RunId) : NodeFileLine;

    internal sealed record NodeFileNodeLine(ExecutionNodeEntry Node) : NodeFileLine;

    /// <summary>An unreadable row (broken JSON, a missing required field, or a kind other than meta and node). The caller counts it (never skips it silently).</summary>
    internal sealed record NodeFileBrokenLine : NodeFileLine
    {
        public static readonly NodeFileBrokenLine Instance = new();
    }

    /// <summary>Reads one row of a node file (the inverse mapping of the same schema knowledge as the writing side). Only files of Recordings are read, so rows that exist only in session chunks (lost, rotated) are unreadable rows.</summary>
    public static NodeFileLine ParseLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("type", out var typeProperty)
                || typeProperty.ValueKind != JsonValueKind.String
                || !ExternalVocabulary.TryParse<TraceLogLineType>(typeProperty.GetString(), out var type))
            {
                return NodeFileBrokenLine.Instance;
            }

            switch (type)
            {
                case TraceLogLineType.Meta:
                {
                    var meta = RequiredJsonProperties.HasAll(root, "runId", "tickRange") ? root.Deserialize<NodeFileMetaRecord>(SerializerOptions) : null;
                    return meta == null ? NodeFileBrokenLine.Instance : new NodeFileMetaLine(meta.RunId);
                }

                case TraceLogLineType.Node:
                {
                    // Numbers start from 1. A node of 0 or less cannot be distinguished from "no node", so the row is broken.
                    var node = RequiredJsonProperties.HasAll(root, "node", "buildId", "stmtId", "thread") ? root.Deserialize<NodeRecord>(SerializerOptions) : null;
                    return node is not { Node: > 0 } || node.Parent is < 0 || node.StmtId < 0 || node.Iteration is <= 0
                        ? NodeFileBrokenLine.Instance
                        : new NodeFileNodeLine(new ExecutionNodeEntry(node.BuildId, node.Node, node.Parent ?? 0, node.StmtId, node.Thread, node.Iteration ?? 0));
                }

                default:
                    return NodeFileBrokenLine.Instance;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return NodeFileBrokenLine.Instance;
        }
    }

    private static string Serialize<T>(T record) => JsonSerializer.Serialize(record, SerializerOptions) + "\n";
}
