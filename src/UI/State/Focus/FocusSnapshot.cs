using RealtimeDebugger.Observation.Public.FocusLinks;

namespace RealtimeDebugger.UI.State.Focus;

/// <summary>
/// Copy of the values of the Focus. Used for the result of resolving a <see cref="FocusLink"/> (the form the URL states) where the Focus reads, and as what a one-time announcement compares against to see "whether the Focus moved from there".
/// </summary>
/// <remarks>
/// The difference from the URL is that it holds the file number (<paramref name="FileIndex"/>). The number is valid only within the Map of one build, so it is not put in the URL;
/// it is looked up from the relative path in the Map of where the Focus reads and held here.
/// </remarks>
/// <param name="FileIndex">fileId in the Instrumentation Map.</param>
/// <param name="MethodIndex">methodId within the file in the Instrumentation Map.</param>
internal sealed record FocusSnapshot(string? RecordingId, Guid? RunId, Guid? BuildId, int? FileIndex, int? MethodIndex, int? StatementId, ulong? TickSeq)
{
    public string? ProjectStableKey { get; init; }

    public string? FileRelativePath { get; init; }

    public long? ExecutionNodeId { get; init; }

    public ulong? HitSeq { get; init; }

    /// <summary>Converts to the form the URL states (the file is stated only by its relative path).</summary>
    public FocusLink ToLink() =>
        new(RecordingId, RunId, BuildId, MethodIndex, StatementId, TickSeq)
        {
            ProjectStableKey = ProjectStableKey,
            FileRelativePath = FileRelativePath,
            ExecutionNodeId = ExecutionNodeId,
            HitSeq = HitSeq,
        };
}
