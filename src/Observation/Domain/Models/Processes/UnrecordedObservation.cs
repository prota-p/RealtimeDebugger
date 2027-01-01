using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Reason why an observation could not be put in the record of the run. The scope of every one is the whole run, and they are not counted per tick.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum UnrecordedObservationReason
{
    /// <summary>The registration of the project was rejected (the Map cannot be read, or the BuildId does not match). Observations of that project are not recorded for the whole run.</summary>
    ProjectRejected,

    /// <summary>An observation of an unregistered BuildId arrived (the debuggee failed to send the registration, the registration arrived before the process and was rejected, etc.).</summary>
    ProjectNotRegistered,

    /// <summary>A tick with a corrupt tick number or time was discarded (a broken or fake peer). Which tick it was is unknown.</summary>
    InvalidTick,

    /// <summary>A record with a malformed BuildId was discarded (which project it belongs to is also unknown). Happens only with a broken or fake peer.</summary>
    InvalidRecord,

    /// <summary>An exception during tick processing discarded the rest of that tick (all later ticks if the tick processing loop stopped). How far it was recorded is unknown.</summary>
    TickProcessingFailed,

    /// <summary>A tick the debuggee tried to send did not arrive (lost by disconnection, or failed during assembly). Found by the inconsistency between the numbers it tried to send and those received. The count is unknown.</summary>
    TicksNotReceived,

    /// <summary>The debugger discarded a message that it cannot decode or that has no receiver (version mismatch or a broken peer). The contents are unknown, so what was not recorded is also unknown.</summary>
    UnknownMessage,

    /// <summary>It is in the record on screen, but could not be or was not written to the session files (no key, pointing outside the session, or a writer failure).</summary>
    NotWrittenToSession,
}

/// <summary>Mark of an observation that could not be put in the record of the run (its scope is the whole run). One per reason × BuildId, holding the first seen tick.</summary>
/// <remarks>
/// An observation of an unregistered BuildId is certain not to belong to any registered project. "Absent" for a registered project can still be trusted, and
/// this mark says "this run has a project that is not recorded". A tick loss that can be attributed to a project is on the Observation Loss side.
/// Both are facts that never disappear, and this is placed in the sequence of facts like Observation Loss (only its scope is the whole run).
/// </remarks>
/// <param name="BuildId">The project concerned. null when unknown (the whole tick was discarded).</param>
/// <param name="ProjectName">The project name stated at registration. null if unknown.</param>
/// <param name="FirstTickSeq">The first seen tick. null when the tick number itself is corrupt, and when it is before any tick (at registration).</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record UnrecordedObservation(
    UnrecordedObservationReason Reason,
    Guid? BuildId,
    string? ProjectName,
    ulong? FirstTickSeq);
