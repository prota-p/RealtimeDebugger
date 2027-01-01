using RealtimeDebugger.Observation.Public.Recording;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Request of `POST /api/freeze`. Freeze bundles all runs, so it names no target.</summary>
/// <param name="Note">Note attached to the Recording (`note` of `recording-info.json`).</param>
[Governance.ExternalShape]
public sealed record FreezeCommandRequest(string? Note = null);

/// <summary>Result of Freeze. The reason is returned as a code, without prose (the reader makes the wording from status).</summary>
[Governance.ExternalShape]
public enum FreezeCommandStatus
{
    /// <summary>A Recording was materialized. <see cref="FreezeCommandResponse.RecordingId"/> names it in the list and for opening, and <see cref="FreezeCommandResponse.RecordingPath"/> is the storage location.</summary>
    Success = 1,

    /// <summary>Cannot Freeze because there is no output location (`RtdRootPath` not set).</summary>
    OutputUnavailable = 2
}

/// <summary>Response of `POST /api/freeze`.</summary>
/// <param name="Status">The result.</param>
/// <param name="RecordingId">Folder name directly under `recordings/` (names it in the list and for opening). Has a value only on Success.</param>
/// <param name="RecordingPath">Absolute path of the Recording. Has a value only on Success.</param>
/// <param name="NotFrozen">Projects that Freeze did not put in this Recording (only on Success. Always present, even if empty). A reason other than empty does not mean "there was no such project".</param>
[Governance.ExternalShape]
public sealed record FreezeCommandResponse(FreezeCommandStatus Status, string? RecordingId, string? RecordingPath, IReadOnlyList<FreezeNotFrozenProject>? NotFrozen = null);

/// <summary>One project that Freeze did not put in the Recording (run, build, name, reason. Same content as `runs[].notFrozen[]` of `recording-info.json`).</summary>
/// <param name="RunId">Run of the project not put in.</param>
/// <param name="BuildId">Build of the project not put in.</param>
/// <param name="Name">Registered name of the project.</param>
/// <param name="Reason">Why it was not put in.</param>
[Governance.ExternalShape]
public sealed record FreezeNotFrozenProject(Guid RunId, Guid BuildId, string Name, RecordingNotFrozenReason Reason);
