namespace RealtimeDebugger.Observation.Public.Notices;

/// <summary>A record of an event by which the debugger tells readers about its own decision or failure. A report about the debugger itself, not an observation fact (Execution Facts).</summary>
/// <remarks>
/// The target uses the existing identifier vocabulary (run id + BuildId + ProjectStableKey + statementId + entry id / recording id); dimensions that do not apply are null.
/// </remarks>
/// <param name="Sequence">A number that increases monotonically within the debugger. Used for ordering and incremental fetch (`?after=`).</param>
/// <param name="At">Real time when it occurred.</param>
/// <param name="Kind">The kind.</param>
/// <param name="RunId">Target run. null if not applicable.</param>
/// <param name="BuildId">Target build. null if not applicable.</param>
/// <param name="ProjectStableKey">Key of the target project. null if not applicable.</param>
/// <param name="StatementId">Target statement. null if not applicable.</param>
/// <param name="EntryId">Entry id of the target configuration. null if not applicable.</param>
/// <param name="RecordingId">Target Recording. null if not applicable.</param>
/// <param name="Revision">For a rejected configuration operation, the configuration revision at the time of the rejection. Reads as "a rejection against the current configuration" only while it equals the current revision.</param>
/// <param name="Detail">Diagnostic data (exception message, path, etc. Not translated). The content may include strings that come from the observed target.</param>
[Governance.ExternalShape]
public sealed record Notice(
    long Sequence,
    DateTimeOffset At,
    NoticeKind Kind,
    Guid? RunId,
    Guid? BuildId,
    string? ProjectStableKey,
    int? StatementId,
    string? EntryId,
    string? RecordingId,
    long? Revision,
    string? Detail);

/// <summary>Kind of a Notice (a closed set. Only what has occurred is added). Holds events where the debugger rejected someone's request (operation, registration), and internal inconsistencies of RTD itself.</summary>
/// <remarks>State types (lamps: Unbound, compile rejection, persistence failure) and the sequence of facts (missing content in records: Loss, marks on a run, projects or rows unreadable in a Recording, Wait) do not go here (ui/problems.md「問題の表示」).</remarks>
[Governance.ExternalShape]
public enum NoticeKind
{
    /// <summary>Input validation rejected a configuration operation (whole replacement, per entry). Recorded whether the UI or the AI requested it. It leaves the Observation Configuration unchanged, so anyone but the requester learns of it only here.</summary>
    ObservationConfigurationRejected,

    /// <summary>Rejected a debuggee registration (no run id / unreadable Map / BuildId mismatch). A process rejection has no target; a project rejection targets the run.</summary>
    RegistrationRejected,

    /// <summary>Did not record a tick from a connection whose run is unknown (no process registration). No target, once per connection. Misses with a known run go in the marks of the run.</summary>
    ObservationNotRecorded,

    /// <summary>Internal inconsistency of RTD itself (occurs only by a bug). <see cref="Notice.Detail"/> says where. Only once per place and run. Do not fully trust the observations of that run.</summary>
    InternalInconsistency,
}
