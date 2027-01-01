using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// That the record of Execution Nodes could not be read in a run of the Opened Recording (a fact about the contents of the Recording; drawn in the sequence of facts).
/// The hits and wait events were read, so in the tree they appear under "a node whose parent has no record".
/// </summary>
/// <param name="Status">Whether the node file was read (the reason if not).</param>
/// <param name="UnreadableLines">Number of lines that could not be read in a file that was read.</param>
internal sealed record RecordingNodeReadIssue(RecordingExecutionNodesReadStatus Status, int UnreadableLines);
