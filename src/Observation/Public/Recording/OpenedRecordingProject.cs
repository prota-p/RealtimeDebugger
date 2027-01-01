using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Public.Recording;

/// <summary>Whether run × project of an Opened Recording could be read (and if not, why). A fact about the content of the Recording, and it does not change while open.</summary>
[Governance.ExternalShape]
public enum RecordingProjectReadStatus
{
    /// <summary>Restored (if there are broken lines, <see cref="OpenedRecordingProject.UnreadableLines"/> has the number).</summary>
    Restored,

    /// <summary>The project's files (execution-timeline, trace-log) do not exist.</summary>
    FilesMissing,

    /// <summary>The file size, or the amount needed to restore, exceeds the limit (a Recording is untrusted input, so it is rejected before reading or allocating).</summary>
    TooLarge,

    /// <summary>A file is broken and cannot be read even line by line (the meta of timeline / trace-log or a loss range is unreadable, or the records contradict each other).</summary>
    Broken,

    /// <summary>The folder name of the run or the key of the project points outside the Recording.</summary>
    PathOutside,
}

/// <summary>State of the Map in the bundled Build Snapshot.</summary>
[Governance.ExternalShape]
public enum RecordingMapState
{
    /// <summary>Bundled and could be read.</summary>
    Bundled,

    /// <summary>Not bundled (it could not be copied at the time of Freeze).</summary>
    NotBundled,

    /// <summary>Bundled, but broken or does not pass validation.</summary>
    Broken,
}

/// <summary>run × project of an Opened Recording: whether it could be read (<see cref="Status"/>), and the coordinate system (the Map of the bundled Build Snapshot and its storage location. The authority for the source and Map of that time).</summary>
/// <remarks>
/// If the Map is not bundled or is broken, both the Map and the storage location are null, and the recorded facts can be read but not drawn on the source (the reason is <see cref="MapState"/>).
/// It is a self-contained artifact, so it does not fall back to the current disk (observation-store.md「Recording の読み取り」).
/// Projects that could not be read are also returned (a project missing from a Recording is a fact to show with its reason, not to drop silently).
/// </remarks>
/// <param name="BuildSnapshot">State of the bundled copy (which files lack the source of that time). null when there is no Map.</param>
/// <param name="UnreadableLines">Number of unreadable lines in the trace-log of a restored project (broken lines, missing required fields, unknown kinds, ticks out of range).</param>
public sealed record OpenedRecordingProject(
    Guid BuildId,
    RecordingProjectReadStatus Status,
    RecordingMapState MapState,
    int UnreadableLines,
    ProjectInstrumentationMap? InstrumentationMap,
    string? BuildSnapshotDirectory,
    BuildSnapshotState? BuildSnapshot);
