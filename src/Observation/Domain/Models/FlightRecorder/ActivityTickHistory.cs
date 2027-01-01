using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Immutable snapshot of the Activity Diffs taken from the Flight Recorder window for a run × project × tick range (the Read Port for the UI's Timeline and for AI). The Layer 1 counterpart of `TraceTickHistory`.</summary>
/// <remarks>
/// Immutable once taken, and unaffected by live recording (diffs are shared by reference because they are immutable). Aggregation (activity amount, hits of the selected statement, rounding per file) is done by the reader's Projection; the diffs pass through here as is.
/// "Why it could not be returned" is expressed by two boundaries: the head side (before RetainedFromTickSeq = outside the window and already folded into the Baseline) and the tail side (after LatestObservedTickSeq = not observed yet).
/// A tick in the range that is absent inside the boundaries may be read as "there was no hit in that tick".
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class ActivityTickHistory
{
    public ulong RequestedFromTickSeq { get; }

    public ulong RequestedToTickSeq { get; }

    /// <summary>Activity Diffs contained in [RequestedFromTickSeq, RequestedToTickSeq] (oldest first). Ticks without hits are not included.</summary>
    public IReadOnlyList<ActivityDiff> Diffs { get; }

    /// <summary>Boundary from which the per-tick Layer 1 record is complete (this tick onward). Anything earlier has been evicted from the ring and folded into the Baseline. 0 = complete from the start of the run.</summary>
    public ulong RetainedFromTickSeq { get; }

    /// <summary>Latest tick observed for this project (the newer of the two layers). 0 = nothing observed yet.</summary>
    public ulong LatestObservedTickSeq { get; }

    /// <summary>
    /// Number of Activity Diffs the window can hold (the effective capacity of the ring). Ticks without hits do not use the window, so this is the number of "ticks with activity", not the number of ticks.
    /// From this and the count of <see cref="Diffs"/>, a reader can count "how many more ticks of activity fit before a given tick leaves the window".
    /// </summary>
    public int WindowCapacity { get; }

    internal ActivityTickHistory(
        ulong requestedFromTickSeq,
        ulong requestedToTickSeq,
        IReadOnlyList<ActivityDiff> diffs,
        ulong retainedFromTickSeq,
        ulong latestObservedTickSeq,
        int windowCapacity = 0)
    {
        WindowCapacity = windowCapacity;
        RequestedFromTickSeq = requestedFromTickSeq;
        RequestedToTickSeq = requestedToTickSeq;
        Diffs = diffs;
        RetainedFromTickSeq = retainedFromTickSeq;
        LatestObservedTickSeq = latestObservedTickSeq;
    }

    /// <summary>The head side of the requested range is outside the window and may be missing.</summary>
    public bool IsHeadTruncated => RequestedFromTickSeq < RetainedFromTickSeq;

    /// <summary>The tail side of the requested range has not been observed yet (in live, the tick has not arrived).</summary>
    public bool IsTailPending => RequestedToTickSeq > LatestObservedTickSeq;
}
