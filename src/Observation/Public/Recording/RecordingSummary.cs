using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Observation.Public.Recording;

/// <summary>Index of one Recording (copy of `recording-info.json`). Represents the outline metadata for the list and for an "Opened Recording".</summary>
/// <remarks>The authority for the detailed metadata is each file in the Recording (run-info.json etc.). The tick space is independent per run, so the tick range is held per project.</remarks>
public sealed record RecordingSummary(
    string RecordingId,
    DateTimeOffset FrozenAt,
    string? Note,
    IReadOnlyList<RecordingRunSummary> Runs);

/// <summary>Outline metadata of one run bundled in a Recording.</summary>
/// <param name="Unrecorded">Marks of observations that could not be put in the records of the run (scope is the whole run. Permanent facts). If empty, there is nothing that was not recorded.</param>
/// <param name="ScreenshotFrames">Number of `Screenshot` images bundled for the run (0 if none). Whoever hands the Recording to others reads from this that it carries pictures of the screen.</param>
/// <param name="Duration">Real time from the first to the last tick of the bundled range. null if unknown (a run with no tick in the range, or a Recording written before the index carried the times).</param>
public sealed record RecordingRunSummary(
    Guid RunId,
    int? ProcessId,
    string ProcessName,
    DateTimeOffset StartedAt,
    string? UserLabel,
    IReadOnlyList<RecordingProjectSummary> Projects,
    IReadOnlyList<UnrecordedObservation> Unrecorded,
    IReadOnlyList<RecordingNotFrozenProject> NotFrozen,
    int ScreenshotFrames = 0,
    TimeSpan? Duration = null);

/// <summary>Result of deleting one saved Recording from the Recordings list.</summary>
public enum RecordingDeleteResult
{
    /// <summary>The folder of the Recording was deleted.</summary>
    Deleted = 1,

    /// <summary>There is no Recording of that id directly under `recordings/` (already deleted, or an id that is not a name in the list).</summary>
    NotFound = 2,

    /// <summary>Some window has it loaded. Not deleted (close it first).</summary>
    Opened = 3,

    /// <summary>This debugger is writing it now. Not deleted.</summary>
    Writing = 4,

    /// <summary>The files could not be deleted (in use by another program, or no permission). Part of the folder may remain, and then the list shows it as one that cannot be opened.</summary>
    Failed = 5,
}

/// <summary>The first and the last `Screenshot` of a Recording, small, for telling Recordings apart in the list without opening them. Read from the files of the Recording each time.</summary>
/// <param name="RunId">The run the two images belong to (the first run of the Recording that carries images).</param>
/// <param name="Last">null if the run carries only one image.</param>
/// <param name="OtherRunsWithScreenshots">Number of other runs of the Recording that carry images too (not shown here).</param>
public sealed record RecordingPreview(Guid RunId, Screenshots.ScreenshotThumbnail First, Screenshots.ScreenshotThumbnail? Last, int OtherRunsWithScreenshots);

/// <summary>Why Freeze did not put a project of the run in the Recording.</summary>
[Governance.ExternalShape]
public enum RecordingNotFrozenReason
{
    /// <summary>The records exceed the reader's limit (to keep the rule that what was written can be opened).</summary>
    TooLarge,

    /// <summary>Could not be put in while writing (occurs only by an inconsistency of RTD itself. Rare, so the reasons are not separated, and details are in the log).</summary>
    Other,

    /// <summary>There are no records in the window. There really was nothing, so this is not loss.</summary>
    Empty,
}

/// <summary>A project of a run that Freeze did not put in the Recording (with the reason). Listed in the index so that the opening side does not read it as "there was none".</summary>
public sealed record RecordingNotFrozenProject(Guid BuildId, string ProjectName, RecordingNotFrozenReason Reason);

/// <summary>Why the index (recording-info.json) of a Recording cannot be read. The current state of the disk before looking at the content; it goes away when fixed (lamp).</summary>
public enum UnreadableRecordingReason
{
    /// <summary>The index does not exist, is too large, or cannot be read (IO).</summary>
    Unreadable,

    /// <summary>The index is broken (JSON, required fields, unknown vocabulary).</summary>
    Broken,

    /// <summary>A Recording of a previous format that lacks a field the current writer always writes (not opened, because a missing value would be read as "none").</summary>
    OldFormat,

    /// <summary>This debugger is writing it now (the index is written last). It can be read once writing finishes. It is not broken.</summary>
    Writing,
}

/// <summary>A Recording in the list whose index cannot be read (name and reason only. Cannot be opened).</summary>
public sealed record UnreadableRecording(string RecordingId, UnreadableRecordingReason Reason);

/// <summary>List of Recordings: those whose index could be read (can be opened), and those that cannot be read (with the reason). Unreadable ones are not silently dropped from the list either.</summary>
public sealed record RecordingList(IReadOnlyList<RecordingSummary> Recordings, IReadOnlyList<UnreadableRecording> Unreadable)
{
    public static readonly RecordingList Empty = new([], []);
}

/// <summary>Extracted range of one project in a run. BuildId is the identity of observation facts and the reference into the bundled `builds/`.</summary>
/// <param name="BuildSnapshot">Whether the source of the bundled copy is complete (<see cref="BuildSnapshotSource.NotAvailable"/> means there is no copy at all, and the source and Map of that time cannot be read from this Recording).</param>
/// <param name="BuildSnapshotReason">Why the source of the copy is missing entirely or could not be bundled.</param>
/// <param name="ProjectName">Registered name (same as the Explorer on the screen).</param>
/// <param name="ProjectStableKey">Name used to refer to it. null for a project without a key.</param>
public sealed record RecordingProjectSummary(
    string ProjectName,
    string? ProjectStableKey,
    Guid BuildId,
    ulong FromTickSeq,
    ulong ToTickSeq,
    BuildSnapshotSource BuildSnapshot,
    BuildSnapshotMissingReason? BuildSnapshotReason);
