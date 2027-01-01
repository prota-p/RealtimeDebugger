using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Point-in-time copy of the Flight Recorder (the input of Freeze). Bundles, at the same moment, a copy of the Baseline, a list of immutable references to Activity Diffs, and a list of immutable references to Trace Tick Records (both oldest first).</summary>
/// <remarks>Immutable once taken, and unaffected by live recording. Diffs / Records are immutable records, so sharing references is enough, and only the Baseline array is copied (zero-copy freeze).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class FlightRecorderHistory
{
    /// <summary>Activity Diffs that were held in the ring (oldest first).</summary>
    public IReadOnlyList<ActivityDiff> Diffs { get; }

    /// <summary>Trace Tick Records that were held in the ring (oldest first). They follow the Layer 1 window, so none exist before BeginTickSeq (except temporary leftovers until Layer 1 evicts).</summary>
    public IReadOnlyList<TraceTickRecord> TraceTickRecords { get; }

    /// <summary>Boundary from which the Layer 2 record is complete (this tick onward). If it is after BeginTickSeq, [BeginTickSeq, this value - 1] is the Layer 2 loss (the gaps of Freeze). 0 = complete from the start of the run.</summary>
    public ulong TraceRetainedFromTickSeq { get; }

    public int StatementCount { get; }

    /// <summary>The point in time the Baseline represents (the tick of the last evicted diff; for a record started midway, immediately before its first tick). 0 = from the start of the run.</summary>
    public ulong BaselineTickSeq { get; }

    /// <summary>The derived state of Layer 2 (Latest Recorded Values, held, last waits, current set) as of the origin of the Layer 2 window (immediately before <see cref="TraceRetainedFromTickSeq"/>). The evicted records folded together.</summary>
    internal ProjectTraceState TraceBaseline { get; }

    private readonly ulong[] _baseline;

    internal FlightRecorderHistory(
        ulong[] baseline,
        IReadOnlyList<ActivityDiff> diffs,
        IReadOnlyList<TraceTickRecord> traceTickRecords,
        ulong traceRetainedFromTickSeq,
        ProjectTraceState traceBaseline,
        ulong baselineTickSeq,
        int statementCount)
    {
        BaselineTickSeq = baselineTickSeq;
        _baseline = baseline;
        Diffs = diffs;
        TraceTickRecords = traceTickRecords;
        TraceRetainedFromTickSeq = traceRetainedFromTickSeq;
        TraceBaseline = traceBaseline;
        StatementCount = statementCount;
    }

    public bool IsEmpty => Diffs.Count == 0;

    /// <summary>First tick of the range (the oldest diff in the ring). 0 if empty.</summary>
    public ulong BeginTickSeq => Diffs.Count > 0 ? Diffs[0].TickSeq : 0;

    /// <summary>Last tick of the range (the latest recorded tick of the two layers). A last tick recorded only by Layer 2 (such as a WaitPoint release without execution) is also included in the range. 0 if empty.</summary>
    public ulong EndTickSeq => Diffs.Count > 0
        ? Math.Max(Diffs[^1].TickSeq, TraceTickRecords.Count > 0 ? TraceTickRecords[^1].TickSeq : 0)
        : 0;

    /// <summary>Last hit TickSeq as of immediately before the start (Begin) of the range. 0 = not executed as of the start of the range.</summary>
    public ulong GetBaselineLastHitSeq(int statementId)
        => (uint)statementId < (uint)_baseline.Length ? _baseline[statementId] : 0;
}
