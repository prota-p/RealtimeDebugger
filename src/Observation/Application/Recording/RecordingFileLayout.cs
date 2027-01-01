using RealtimeDebugger.Observation.Application.Session;

namespace RealtimeDebugger.Observation.Application.Recording;

/// <summary>The single owner of the file layout of `.rtd/recordings/` (Recording = facts preserved by Freeze).</summary>
/// <remarks><see cref="RecordingJsonlFormatter"/> owns the schema (record format); this holds only the storage locations.</remarks>
internal static class RecordingFileLayout
{
    public const string RtdDirectoryName = SessionFileLayout.RtdDirectoryName;

    public const string RecordingsDirectoryName = "recordings";

    /// <summary>Assembles the absolute path of `recordings/` from the `.rtd/` directory (<see cref="Public.RtdRootState.DirectoryPath"/>).</summary>
    public static string BuildRecordingsDirectory(string rtdDirectory) => Path.Combine(rtdDirectory, RecordingsDirectoryName);

    public const string RecordingInfoFileName = "recording-info.json";

    // The run level (runs/<startTime_shortRunId>/ and run-info.json) has the same form as the session, and borrows the names and assembly from SessionFileLayout
    // (project folders under `runs/` are resolved with SessionFileLayout.TryResolveRunProjectDirectory; the names inside a Recording are untrusted input).
    public const string RunsDirectoryName = SessionFileLayout.RunsDirectoryName;

    public const string RunInfoFileName = SessionFileLayout.RunInfoFileName;

    /// <summary>Folder for the bundled Build Snapshots (the same form as `builds/` on the session side; one copy per BuildId).</summary>
    public const string BuildsDirectoryName = SessionFileLayout.BuildsDirectoryName;

    public const string ExecutionTimelineFileName = "execution-timeline.jsonl";

    public const string TraceLogExtractFileName = "trace-log.jsonl";

    /// <summary>File of the Execution Nodes of the run (directly under the run; the nodes reached by following parents to the end from the hits in the range). There is no file if there are no nodes.</summary>
    public const string ExecutionNodesFileName = "execution-nodes.jsonl";

    /// <summary>recording-id (the folder name). Based on real time, in a form easy for humans to sort and identify. The store adds a suffix for collisions within the same second.</summary>
    public static string BuildRecordingId(DateTimeOffset frozenAt) => frozenAt.ToString("yyyy-MM-dd_HHmmss");
}
