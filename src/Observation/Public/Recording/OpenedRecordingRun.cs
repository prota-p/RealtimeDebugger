namespace RealtimeDebugger.Observation.Public.Recording;

/// <summary>Whether the Execution Node file (`execution-nodes.jsonl`) of a run of an Opened Recording could be read (and if not, why). Does not change while open.</summary>
[Governance.ExternalShape]
public enum RecordingExecutionNodesReadStatus
{
    /// <summary>Could be read (if there are unreadable lines, <see cref="OpenedRecordingRun.ExecutionNodesUnreadableLines"/> has the number).</summary>
    Restored,

    /// <summary>There is no file. The run had no record of nodes (not a problem).</summary>
    NotRecorded,

    /// <summary>The file is larger than the limit (a Recording is untrusted input, so it is rejected before reading).</summary>
    TooLarge,

    /// <summary>The file cannot be read, or its content is broken.</summary>
    Broken,

    /// <summary>A file of another run (the run in the first line does not match, or there is no first line). Not used.</summary>
    OtherRun,

    /// <summary>The folder name of the run points outside the Recording.</summary>
    PathOutside,
}

/// <summary>Whether the per-run file of a run of an Opened Recording could be read. For projects, see <see cref="OpenedRecordingProject"/>.</summary>
/// <remarks>
/// Even if the nodes could not be read, the trace events of hits and waits can be (the node number is on the trace event's side). A trace event that refers to an unreadable node has an unknown parent.
/// </remarks>
/// <param name="ExecutionNodesStatus">Whether the Execution Node file could be read.</param>
/// <param name="ExecutionNodesUnreadableLines">Number of unreadable lines in a file that could be read (broken lines, missing required fields, unknown kinds).</param>
public sealed record OpenedRecordingRun(
    Guid RunId,
    RecordingExecutionNodesReadStatus ExecutionNodesStatus,
    int ExecutionNodesUnreadableLines)
{
    /// <summary>The record of nodes has loss (the file could not be read, or it had unreadable lines).</summary>
    public bool HasExecutionNodesGap =>
        ExecutionNodesStatus is not (RecordingExecutionNodesReadStatus.Restored or RecordingExecutionNodesReadStatus.NotRecorded) || ExecutionNodesUnreadableLines > 0;
}
