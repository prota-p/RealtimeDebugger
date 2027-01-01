using System.Text;
using System.Text.Json;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.ExecutionActivity;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The single owner of the schema knowledge of `execution-activity.jsonl` (<see cref="SessionManifestFormatter"/> for `session-info.json` / `run-info.json`).</summary>
/// <remarks>
/// JSONL with one record per row. The only readers are AI, assumed to narrow it down with grep, so each row has both file / line / method (the resolved position) and
/// stmtId (the key to write in the configuration), and its meaning is complete on its own.
/// </remarks>
internal static class ExecutionActivityJsonlFormatter
{
    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.Options;

    /// <summary>Kind of a row of execution-activity (the `type` field).</summary>
    [Governance.ExternalShape]
    private enum ExecutionActivityLineType
    {
        /// <summary>First row (what the file belongs to, and the tick when it was written).</summary>
        Meta,

        /// <summary>Last execution of one method (an aggregate of the stmt rows).</summary>
        Method,

        /// <summary>Last execution of one statement.</summary>
        Stmt,
    }

    /// <summary>First row (which run and build, and as of when, the footprint is of).</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionActivityLineType.Meta"/>).</param>
    /// <param name="Project">Key of the project. The field is absent for a project without a key.</param>
    /// <param name="RunId">Run of the footprint.</param>
    /// <param name="BuildId">Build of the footprint. Look up statementId in the Instrumentation Map of this build.</param>
    /// <param name="ProcessId">Process id of the debuggee. The field is absent for a run where it cannot be read.</param>
    /// <param name="TickSeq">Tick of the time this file represents (as-of).</param>
    /// <param name="TickAt">Real time of <paramref name="TickSeq"/>.</param>
    /// <param name="TickMs">Measured real duration of one tick (in milliseconds). The field is absent while only 1 tick has been seen.</param>
    /// <param name="StartedAt">Real time of the first tick observed in this run.</param>
    [Governance.ExternalShape]
    private sealed record MetaRecord(ExecutionActivityLineType Type, string? Project, Guid RunId, Guid BuildId, int? ProcessId, ulong TickSeq, DateTimeOffset TickAt, double? TickMs, DateTimeOffset StartedAt);

    /// <summary>Last execution of one method (an aggregate of the stmt rows). A method never executed has no row.</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionActivityLineType.Method"/>).</param>
    /// <param name="File">File of the method (relative path within the project, separated by `/`).</param>
    /// <param name="Method">Method name in the Map.</param>
    /// <param name="LastTick">Tick when any statement of the method was last executed.</param>
    [Governance.ExternalShape]
    private sealed record MethodRecord(ExecutionActivityLineType Type, string File, string Method, ulong LastTick);

    /// <summary>Last execution of one statement. A statement never executed has no row (no row = did not run).</summary>
    /// <param name="Type">Kind of the row (<see cref="ExecutionActivityLineType.Stmt"/>).</param>
    /// <param name="File">File of the statement (relative path within the project, separated by `/`).</param>
    /// <param name="Line">Start line of the statement.</param>
    /// <param name="Method">Method name of the statement. Empty for a statement that belongs to no method.</param>
    /// <param name="StmtId">Statement number in the Instrumentation Map (the number to write in the configuration).</param>
    /// <param name="LastTick">Tick when it was last executed.</param>
    [Governance.ExternalShape]
    private sealed record StatementRecord(ExecutionActivityLineType Type, string File, int Line, string Method, int StmtId, ulong LastTick);

    /// <summary>Assembles the whole Execution Activity snapshot of one project. snapshot is immutable, so this may be called outside the window of the tick consumer callback (in a background task).</summary>
    /// <param name="runId">Identifier of the run that writes (also put in the meta so that the run it belongs to can be traced from the file alone).</param>
    /// <param name="firstTickAt">Real time of the first tick observed from this run (startedAt of the meta, and also the starting point for measuring tickMs).</param>
    /// <param name="firstTickSeq">TickSeq paired with firstTickAt.</param>
    public static string Format(ExecutionActivitySnapshot snapshot, Guid runId, DateTimeOffset firstTickAt, ulong firstTickSeq)
    {
        var map = snapshot.InstrumentationMap;

        // tickMs does not reach the debugger side (it is a dispatch setting of the debuggee), so measure it from a pair of tick real times. Not output while only 1 tick has been seen.
        double? tickMs = snapshot.TickSeq > firstTickSeq
            ? Math.Round((snapshot.Timestamp - firstTickAt).TotalMilliseconds / (snapshot.TickSeq - firstTickSeq), 2)
            : null;

        var builder = new StringBuilder();
        // buildId doubles as a reference to `session/builds/<buildId>/` (the folder of the Build Snapshot).
        AppendRecord(builder, new MetaRecord(ExecutionActivityLineType.Meta, map.ProjectStableKey.Length == 0 ? null : map.ProjectStableKey, runId, map.BuildId, snapshot.ProcessId, snapshot.TickSeq, snapshot.Timestamp, tickMs, firstTickAt));

        var files = snapshot.EnumerateFiles().ToList();

        // Place the method aggregates before the stmt details (overview → details; an order that also holds up to plain reading without grep).
        foreach (var (fileIndex, _) in files)
        {
            if ((uint)fileIndex >= (uint)map.FileMappings.Count)
            {
                continue;
            }

            var file = map.FileMappings[fileIndex];
            var filePath = NormalizePath(file.FileRelativePath);
            foreach (var (methodIndex, lastHit) in snapshot.EnumerateMethods(fileIndex))
            {
                if ((uint)methodIndex >= (uint)file.MethodMappings.Count)
                {
                    continue;
                }

                AppendRecord(builder, new MethodRecord(ExecutionActivityLineType.Method, filePath, file.MethodMappings[methodIndex].MethodName, lastHit));
            }
        }

        foreach (var (fileIndex, _) in files)
        {
            if ((uint)fileIndex >= (uint)map.FileMappings.Count)
            {
                continue;
            }

            var file = map.FileMappings[fileIndex];
            var filePath = NormalizePath(file.FileRelativePath);
            var statements = snapshot.EnumerateStatements(fileIndex)
                .Where(statement => (uint)statement.StatementId < (uint)map.StatementMappings.Count)
                .Select(statement => (statement.StatementId, statement.LastHitSeq, Mapping: map.StatementMappings[statement.StatementId]))
                .OrderBy(statement => statement.Mapping.Span.StartLine)
                .ThenBy(statement => statement.StatementId);

            foreach (var (statementId, lastHit, mapping) in statements)
            {
                var methodName = (uint)mapping.MethodId < (uint)file.MethodMappings.Count
                    ? file.MethodMappings[mapping.MethodId].MethodName
                    : string.Empty;
                AppendRecord(builder, new StatementRecord(ExecutionActivityLineType.Stmt, filePath, mapping.Span.StartLine, methodName, statementId, lastHit));
            }
        }

        return builder.ToString();
    }

    private static void AppendRecord<T>(StringBuilder builder, T record)
        => builder.Append(JsonSerializer.Serialize(record, SerializerOptions)).Append('\n');

    // FileRelativePath of the Instrumentation Map may contain OS-dependent separators. Normalize to `/`, the same as ProjectStableKey, to keep grep consistent.
    private static string NormalizePath(string path) => path.Replace('\\', '/');
}
