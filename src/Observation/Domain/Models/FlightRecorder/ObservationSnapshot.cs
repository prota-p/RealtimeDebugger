using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Observation Snapshot as of tick T. The accumulation of both layers (Layer 1 = last hit per statement, Layer 2 = Latest Recorded Value per statement, held, last wait) and the records of T itself. The Read Port for seeking.</summary>
/// <remarks>
/// An immutable value that Observation builds by folding from the Baseline (or a checkpoint) to T, with the same semantics as what a live tick carries to the UI store
/// (Layer 1 is the same executed_bits; Layer 2 is the last hit in arrival order within the same tick). The UI store copies it whole and replaces its snapshot.
/// Latest Recorded Values are held beyond the window (records discarded from the window are also folded into the origin state). However, Layer 2 can discard records before Layer 1 because of its own memory limit,
/// so if T is inside that range, the Latest Recorded Value of a statement whose last hit is in the range that could not be folded (<see cref="TraceUnknownRange"/>) is "unknown", not "absent"
/// (<see cref="LatestTraceStatusOf"/>).
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class ObservationSnapshot
{
    private readonly ulong[] _lastHitByStatement;

    // For the derived state of Layer 2, holds the owner of the folding (ProjectTraceState) as is. Arrays are not rebuilt for the snapshot.
    private readonly ProjectTraceState _trace;

    public ulong TickSeq { get; }

    /// <summary>Layer 1 record of T. null if T has no hits.</summary>
    public ActivityDiff? Activity { get; }

    /// <summary>Layer 2 record of T. null if T has no Layer 2 facts (or it is before the retention boundary and was discarded).</summary>
    public TraceTickRecord? Trace { get; }

    /// <summary>Range of ticks (both ends inclusive) of the hits that could not be folded into the Layer 2 accumulation (their records were discarded). null = all hits up to T have been folded.</summary>
    public TickSeqRange? TraceUnknownRange => _trace.MissingRange;

    /// <summary>Latest tick observed for this project (the newer of the two layers). If T is after this, the snapshot is the same as the latest state.</summary>
    public ulong LatestObservedTickSeq { get; }

    internal ObservationSnapshot(
        ulong tickSeq,
        ulong[] lastHitByStatement,
        ProjectTraceState traceState,
        ActivityDiff? activity,
        TraceTickRecord? trace,
        ulong latestObservedTickSeq)
    {
        TickSeq = tickSeq;
        _lastHitByStatement = lastHitByStatement;
        _trace = traceState;
        Activity = activity;
        Trace = trace;
        LatestObservedTickSeq = latestObservedTickSeq;
    }

    public int StatementCount => _lastHitByStatement.Length;

    /// <summary>Layer 1 accumulation: last hit tick per statement (index = statementId; 0 = not executed as of T).</summary>
    public ReadOnlySpan<ulong> LastHitByStatement => _lastHitByStatement;

    /// <summary>Last hit tick of the statement as of T. 0 if not executed or out of range.</summary>
    public ulong LastHitSeqOf(int statementId)
        => (uint)statementId < (uint)_lastHitByStatement.Length ? _lastHitByStatement[statementId] : 0;

    /// <summary>Layer 2 accumulation: Latest Recorded Value of the statement as of T (the last TraceHit at or before T). null if absent, out of range, or unknown.</summary>
    public RecordedTraceValue? LatestTraceOf(int statementId) => _trace.LatestOf(statementId);

    /// <summary>Layer 2 accumulation: statements held at a WaitPoint (finite or infinite) as of T.</summary>
    /// <remarks>The held list of a record discarded from the window is also folded into the origin state, so it is counted. However, if T is inside a range that only Layer 2 discarded and there is no checkpoint before it, earlier held states appear as "absent".</remarks>
    public IReadOnlyDictionary<int, HeldStatement> Held => _trace.Held;

    /// <summary>Layer 2 accumulation: the current set as of T (the set last switched to by T). null means unknown.</summary>
    public ObservationSetRef? CurrentSet => _trace.CurrentSet;

    /// <summary>Layer 2 accumulation: last wait per statement as of T (finite or infinite WaitPoint).</summary>
    /// <remarks>Folded into the origin state like held, and can appear as "absent" only inside a range that only Layer 2 discarded.</remarks>
    public IReadOnlyDictionary<int, WaitedStatement> Waited => _trace.Waited;

    /// <summary>
    /// The answer to "what is the value of this statement as of T?": whether the value of the last execution was captured (<see cref="LatestTraceStatus"/>).
    /// <see cref="LatestTraceOf"/> returns the last captured value regardless of the answer, so readers read it as "the value as of T" only when the answer is <see cref="LatestTraceStatus.Recorded"/>.
    /// </summary>
    public LatestTraceStatus LatestTraceStatusOf(int statementId)
        => LatestTraceStatusFor(LastHitSeqOf(statementId), LatestTraceOf(statementId)?.TickSeq, TraceUnknownRange);

    /// <summary>
    /// How the answer is decided (the snapshot and the UI store answer by the same rule). Compares the tick of the last execution with the tick of the last captured value. The value's tick can be newer
    /// (the executing side goes in the order "mark as executed → capture the value", and if a tick is sent in between, the value goes into the next tick), so that case is also read as captured.
    /// </summary>
    /// <param name="lastHitTickSeq">Tick of the last execution up to T. 0 means not executed.</param>
    /// <param name="latestTraceTickSeq">Tick of the last value captured up to T. null if none.</param>
    /// <param name="traceUnknownRange">Range whose value records were discarded and could not be folded. null if none.</param>
    public static LatestTraceStatus LatestTraceStatusFor(ulong lastHitTickSeq, ulong? latestTraceTickSeq, TickSeqRange? traceUnknownRange)
    {
        if (latestTraceTickSeq is { } recorded && recorded >= lastHitTickSeq)
        {
            return LatestTraceStatus.Recorded;
        }

        if (lastHitTickSeq == 0)
        {
            return LatestTraceStatus.NotExecuted;
        }

        return traceUnknownRange is { } unknown && lastHitTickSeq >= unknown.FromTickSeq && lastHitTickSeq <= unknown.ToTickSeq
            ? LatestTraceStatus.Unknown
            : LatestTraceStatus.NotRecorded;
    }
}

/// <summary>The answer for the Latest Recorded Value of a statement as of tick T. Decided by whether the value of the last execution was captured; an earlier captured value is never substituted.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum LatestTraceStatus
{
    /// <summary>Never executed up to T.</summary>
    NotExecuted,

    /// <summary>The value of the last execution was captured (the last captured value is the value as of T).</summary>
    Recorded,

    /// <summary>The value of the last execution was not captured (an earlier captured value is not the value as of T).</summary>
    NotRecorded,

    /// <summary>Unknown whether the value of the last execution was captured (its tick is inside a range whose value records were discarded).</summary>
    Unknown,
}

/// <summary>Range of ticks (both ends inclusive).</summary>
/// <param name="FromTickSeq">First tick of the range.</param>
/// <param name="ToTickSeq">Last tick of the range.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public readonly record struct TickSeqRange(ulong FromTickSeq, ulong ToTickSeq);

/// <summary>Latest Recorded Value per statement. Which tick the hit belongs to, and the hit itself (a reference to an immutable value that contains the value tree).</summary>
[DomainRole(DomainRole.ValueObject)]
public sealed record RecordedTraceValue(ulong TickSeq, TraceHitEntry Hit);

/// <summary>One statement whose Latest Recorded Value changed in one tick. A difference carried in the tick update; the value is a reference to the record in the ring.</summary>
/// <remarks>The reader (the UI store) only applies this to its own dense array and does not rebuild values (observation-store.md「観測事実の保持と取り出し」).</remarks>
[DomainRole(DomainRole.ValueObject)]
public readonly record struct LatestTraceValueChange(int StatementId, RecordedTraceValue Value);
