using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Immutable snapshot of the Trace Tick Records taken from the Flight Recorder window for a run × project × tick range (the Read Port for the UI's Trace Log, Freeze, and AI).</summary>
/// <remarks>
/// Immutable once taken, and unaffected by live recording (records are shared by reference because they are immutable).
/// "The range that could be returned" is read from Records, and "why it could not be returned" is expressed by two boundaries: the head side (before RetainedFromTickSeq = outside the window or already evicted) and
/// the tail side (after LatestObservedTickSeq = not observed yet). A tick in the range that is absent inside the boundaries may be read as "there were no Layer 2 facts in that tick".
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class TraceTickHistory
{
    public ulong RequestedFromTickSeq { get; }

    public ulong RequestedToTickSeq { get; }

    /// <summary>Trace Tick Records contained in [RequestedFromTickSeq, RequestedToTickSeq] (oldest first).</summary>
    public IReadOnlyList<TraceTickRecord> Records { get; }

    /// <summary>Boundary from which the Layer 2 record is complete (this tick onward). Anything earlier is outside the Layer 1 window or was evicted by Layer 2's own limit. 0 = complete from the start of the run.</summary>
    public ulong RetainedFromTickSeq { get; }

    /// <summary>Latest tick observed for this project (the newer of the two layers). 0 = nothing observed yet.</summary>
    public ulong LatestObservedTickSeq { get; }

    internal TraceTickHistory(
        ulong requestedFromTickSeq,
        ulong requestedToTickSeq,
        IReadOnlyList<TraceTickRecord> records,
        ulong retainedFromTickSeq,
        ulong latestObservedTickSeq)
    {
        RequestedFromTickSeq = requestedFromTickSeq;
        RequestedToTickSeq = requestedToTickSeq;
        Records = records;
        RetainedFromTickSeq = retainedFromTickSeq;
        LatestObservedTickSeq = latestObservedTickSeq;
    }

    /// <summary>The head side of the requested range is outside the window or already evicted, and may be missing. The UI shows "for anything earlier, see the session files".</summary>
    public bool IsHeadTruncated => RequestedFromTickSeq < RetainedFromTickSeq;

    /// <summary>The tail side of the requested range has not been observed yet (in live, the tick has not arrived).</summary>
    public bool IsTailPending => RequestedToTickSeq > LatestObservedTickSeq;
}
