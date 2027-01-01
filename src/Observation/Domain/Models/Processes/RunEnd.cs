using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>How a run ended.</summary>
[DomainRole(DomainRole.ValueObject)]
public enum RunEndKind
{
    /// <summary>Cut after the debuggee sent the end signal. If everything up to the number in the signal has arrived, the record is complete to the end.</summary>
    Completed,

    /// <summary>Cut without an end signal (abnormal termination or forced termination of the debuggee, or a line disconnection). Anything after the last received tick is unknown.</summary>
    Disconnected,
}

/// <summary>Run End (how it ended, and the last received tick).</summary>
/// <remarks>
/// The end is a present state (a lamp) and disappears if the same run reconnects. The continuation can arrive by resending after a disconnection, so
/// "anything after the last tick is unknown" is not made a permanent mark.
/// </remarks>
/// <param name="LastReceivedTickSeq">The last received tick. null if none has been received.</param>
[DomainRole(DomainRole.ValueObject)]
public sealed record RunEnd(RunEndKind Kind, ulong? LastReceivedTickSeq);
