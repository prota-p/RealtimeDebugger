using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/recordings`. The Recordings the debugger has loaded now (those opened by some window), and what could not be read in them.</summary>
/// <remarks>
/// The same fact as the first row of the Trace Log on the screen (what could not be read in the Opened Recording). Decided when loaded, and does not change while open.
/// Recordings that are not open do not appear here (read the files in `recordings/` directly). Projects that Freeze did not put in are in the index (`runs[].notFrozen` of `recording-info.json`).
/// </remarks>
/// <param name="Recordings">Loaded Recordings. In order of recording id. Empty if none.</param>
[Governance.ExternalShape]
public sealed record RecordingListResponse(IReadOnlyList<OpenedRecordingReadReport> Recordings);

/// <summary>How far one loaded Recording could be read.</summary>
/// <param name="RecordingId">Id of the Recording (folder name under `recordings/`).</param>
/// <param name="Runs">Runs in the index. In the order of the index.</param>
[Governance.ExternalShape]
public sealed record OpenedRecordingReadReport(string RecordingId, IReadOnlyList<OpenedRecordingRunReadReport> Runs);

/// <summary>How far one run of a Recording could be read.</summary>
/// <param name="RunId">Identifier of the run.</param>
/// <param name="Projects">Projects in the index. In the order of the index.</param>
/// <param name="ExecutionNodes">Whether the Execution Node file (`execution-nodes.jsonl` directly under the run) could be read.</param>
[Governance.ExternalShape]
public sealed record OpenedRecordingRunReadReport(
    Guid RunId,
    IReadOnlyList<OpenedRecordingProjectReadReport> Projects,
    OpenedRecordingExecutionNodesReadReport ExecutionNodes);

/// <summary>Whether run × project of a Recording could be read.</summary>
/// <param name="BuildId">Identifier of the build.</param>
/// <param name="Name">Name of the project in the index.</param>
/// <param name="Status">Whether the project's files could be read. If other than <see cref="RecordingProjectReadStatus.Restored"/>, the records of the project are not on the screen.</param>
/// <param name="MapState">State of the bundled Instrumentation Map. If other than <see cref="RecordingMapState.Bundled"/>, the records can be read but not drawn on the source.</param>
/// <param name="UnreadableLines">Number of unreadable lines in the trace-log of a project that could be read. If not 0, the hits, waits and loss of those lines are not on the screen.</param>
[Governance.ExternalShape]
public sealed record OpenedRecordingProjectReadReport(
    Guid BuildId,
    string Name,
    RecordingProjectReadStatus Status,
    RecordingMapState MapState,
    int UnreadableLines);

/// <summary>Whether the Execution Node file of a run of a Recording could be read.</summary>
/// <remarks>Even if it could not be read, the trace events of hits and waits can be. A trace event that refers to an unreadable node has an unknown parent (in the tree on the screen it appears under "nodes with no record of their parent").</remarks>
/// <param name="Status">Whether the file could be read. <see cref="RecordingExecutionNodesReadStatus.NotRecorded"/> means the run had no record of nodes (not a problem).</param>
/// <param name="UnreadableLines">Number of unreadable lines in a file that could be read. If not 0, the nodes of those lines are not in the table.</param>
[Governance.ExternalShape]
public sealed record OpenedRecordingExecutionNodesReadReport(RecordingExecutionNodesReadStatus Status, int UnreadableLines);
