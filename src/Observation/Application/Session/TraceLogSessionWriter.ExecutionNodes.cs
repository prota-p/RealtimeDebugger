using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The part that writes the Execution Node chunks directly under a run (`runs/&lt;run&gt;/execution-nodes/`).</summary>
/// <remarks>
/// In a node chunk, parents can be followed to the end from the hits (of any project) in the same tick range: when a hit is written, its parents are followed in the table of the run, and the nodes not yet written to the chunk are written, parents first.
/// When the chunk changes, the "written nodes" are cleared, so a long-lived node appears in one row per chunk whose hits point to it (reading one chunk is enough).
/// All of it runs inside the consumer task (no lock needed). The lost rows of discarded nodes are written to the node chunk, not to the trace-log of a project.
/// </remarks>
internal sealed partial class TraceLogSessionWriter
{
    // Only for the consumer task (no lock needed). key = RunId.
    private readonly Dictionary<Guid, ExecutionNodeFileState> _executionNodeFiles = [];

    private async Task AppendExecutionNodesAsync(
        ProjectWriterRef hitProject,
        ExecutionNodeTable executionNodes,
        long nodeId,
        ulong tick,
        DateTimeOffset tickAt,
        List<ChunkBuffer> buffers)
    {
        if (!_executionNodeFiles.TryGetValue(hitProject.RunId, out var file))
        {
            file = new ExecutionNodeFileState(hitProject.RunId, hitProject.ExecutionNodesDirectory, hitProject.ProcessId);
            _executionNodeFiles[hitProject.RunId] = file;
        }

        await EnsureExecutionNodeChunkAsync(file, tick, tickAt, buffers).ConfigureAwait(false);
        AppendExecutionNodeLostLines(file, buffers);

        // Most hits point to a node already handled in the same chunk
        if (file.Handled.Contains(nodeId))
        {
            return;
        }

        foreach (var node in executionNodes.CollectWithAncestors([nodeId], file.Handled))
        {
            file.Handled.Add(node.NodeId);
            _projectsByBuild.TryGetValue((file.RunId, node.BuildId), out var nodeProject);
            var line = ExecutionNodeJsonlFormatter.FormatNode(nodeProject?.Map, node);
            file.Budget.Take(line.Length, tick);
            AppendLine(file, buffers, line).AddExecutionNode(file, tick);
        }
    }

    private async Task EnsureExecutionNodeChunkAsync(ExecutionNodeFileState file, ulong tick, DateTimeOffset tickAt, List<ChunkBuffer> buffers)
    {
        // Cut in the same way as project chunks. A node chunk is cut by its own size, so the ticks of the cuts do not line up with trace-log (the reader looks up the chunk that contains the tick of the hit).
        if (file.NextChunkFor(tick, (ulong)options.SessionTraceLogChunkTicks, ChunkSizeCapChars) is not { } next)
        {
            return;
        }

        // Write lost rows not yet written to the previous chunk at the end of that chunk itself.
        AppendExecutionNodeLostLines(file, buffers);

        var chunkPath = Path.Combine(file.Directory, SessionFileLayout.BuildTraceLogChunkFileName(next.StartTick, next.EndTick));
        var metaLine = ExecutionNodeJsonlFormatter.FormatMeta(file.RunId, file.ProcessId, next.StartTick, next.EndTick, tickAt);
        file.OpenChunk(next, chunkPath, metaLine, tickAt);
        var metaBuffer = AppendLineTo(buffers, chunkPath, metaLine);
        metaBuffer.HasMeta = true;
        metaBuffer.ExecutionNodeFile = file;
        await RotateChunksAsync(file, buffers).ConfigureAwait(false);
    }

    // Writes the accumulated lost rows to the current chunk (if the append fails, they come back as rows).
    private static void AppendExecutionNodeLostLines(ExecutionNodeFileState file, List<ChunkBuffer> buffers)
    {
        if (file.LostLines.Count == 0 || file.CurrentChunkPath == null)
        {
            return;
        }

        foreach (var line in file.LostLines)
        {
            var buffer = AppendLine(file, buffers, line);
            buffer.ExecutionNodeFile = file;
            buffer.ExecutionNodeLostLines.Add(line);
        }

        file.LostLines.Clear();
    }

    /// <summary>At the end of the stop, writes all lost rows of nodes not written yet. If they cannot be written, makes them a mark on the run.</summary>
    private async Task FlushExecutionNodeFilesAsync()
    {
        foreach (var file in _executionNodeFiles.Values)
        {
            if (file.LostLines.Count == 0 || file.CurrentChunkPath == null)
            {
                continue;
            }

            try
            {
                // If the meta of the chunk is not written yet, write from the meta (never make a chunk without a meta).
                var content = file.TakeMetaToRewrite() + string.Concat(file.LostLines);
                await fileWriter.AppendFileAsync(file.CurrentChunkPath, content, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ReportExecutionNodeLostNotWritten(file);
                _log.LogWarning(ex, "Failed to append final execution node lost record: {ChunkPath}", file.CurrentChunkPath);
            }

            file.LostLines.Clear();
        }
    }

    /// <summary>The writer loop stopped. Makes the losses left unwritten to the node files marks on the run.</summary>
    private void ReportExecutionNodeFilesStopped()
    {
        foreach (var file in _executionNodeFiles.Values)
        {
            if (file.LostLines.Count > 0)
            {
                ReportExecutionNodeLostNotWritten(file);
                file.LostLines.Clear();
            }
        }
    }

    [Governance.LeavesMark]
    private void ReportExecutionNodeLostNotWritten(ExecutionNodeFileState file)
        => sessionOutputGapReporter?.ReportNotWrittenToSession(
            file.RunId, buildId: null, projectName: null,
            "Lost records of execution nodes could not be written to the run's execution-nodes file before the debugger stopped; some trace hits may point to nodes that are not in the file.");

    private sealed class ExecutionNodeFileState(Guid runId, string directory, int? processId) : ChunkCursor
    {
        public Guid RunId { get; } = runId;
        public string Directory { get; } = directory;
        public int? ProcessId { get; } = processId;

        /// <summary>Nodes written to the current chunk. The ancestors of a written node are written.</summary>
        public HashSet<long> Handled { get; } = [];

        /// <summary>lost rows not written yet (append failures). Written the next time a node is written, or at stop.</summary>
        public List<string> LostLines { get; } = [];

        public override void OpenChunk(ChunkStart start, string chunkPath, string metaLine, DateTimeOffset openedAt)
        {
            base.OpenChunk(start, chunkPath, metaLine, openedAt);
            Handled.Clear();
        }

        /// <summary>Turns the content of a buffer that could not be appended back into losses: returns the lost rows it carried as rows, and counts the node rows as `appendFailed` with their count and tick range.</summary>
        [Governance.MarkSink]
        public void OnAppendFailed(ChunkBuffer buffer)
        {
            LostLines.AddRange(buffer.ExecutionNodeLostLines);
            var nodeCount = buffer.ItemCount;
            if (nodeCount > 0)
            {
                LostLines.Add(TraceLogJsonlFormatter.FormatLost(
                    LostOrigin.Writer, LostReason.AppendFailed, buffer.ItemFromTick, buffer.ItemToTick, nodeCount, kind: LostKind.ExecutionNode));
            }

            if (buffer.HasMeta && CurrentChunkPath == buffer.Path)
            {
                RewriteMetaBeforeNextLine();
            }
        }
    }
}
