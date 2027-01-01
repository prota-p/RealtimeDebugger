using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Trace;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Current value of the derived state of Layer 2 (Latest Recorded Value per statement, held, last wait). Kept inside <see cref="ProjectFlightRecorder"/>.</summary>
/// <remarks>
/// <para>
/// This <see cref="Apply"/> is the only implementation of folding from trace events (`TraceHit` and `Wait Event`) and the held list; LIVE goes by increments per tick,
/// and seeking moves forward from a copy of a checkpoint with the same function (observation-store.md「観測事実の保持と取り出し」).
/// </para>
/// <para>
/// Latest Recorded Values and last waits are not erased by ring eviction, because the window is the retention range of the history, not the lifetime of the current value
/// (the last recorded value remains even after the Tracepoint is removed and after the run ends).
/// </para>
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class ProjectTraceState
{
    private static readonly IReadOnlyDictionary<int, HeldStatement> NoHeld = new Dictionary<int, HeldStatement>();
    private static readonly IReadOnlyDictionary<int, WaitedStatement> NoWaited = new Dictionary<int, WaitedStatement>();

    private readonly RecordedTraceValue?[] _latestByStatement;
    private IReadOnlyDictionary<int, HeldStatement> _held = NoHeld;
    private IReadOnlyDictionary<int, WaitedStatement> _waited = NoWaited;
    private ObservationSetRef? _currentSet;

    public ProjectTraceState(int statementCount)
    {
        _latestByStatement = new RecordedTraceValue?[Math.Max(statementCount, 0)];
    }

    private ProjectTraceState(ProjectTraceState source)
    {
        _latestByStatement = [.. source._latestByStatement];

        // held and waited are immutable values, so share the references instead of copying (they change only by replacement).
        _held = source._held;
        _waited = source._waited;
        _currentSet = source._currentSet;
        MissingRange = source.MissingRange;
    }

    public int StatementCount => _latestByStatement.Length;

    /// <summary>Range of ticks (both ends inclusive) of the hits that could not be folded into this state (their records were discarded). null = no loss.</summary>
    /// <remarks>The Latest Recorded Value of a statement whose last hit is in this range is "unknown". Values outside the range are correct.</remarks>
    public TickSeqRange? MissingRange { get; private set; }

    /// <summary>Marks that the hits of [from, to] could not be folded. Merged with an existing range by taking the enclosing range (losses arise contiguously from the origin side).</summary>
    public void MarkMissing(ulong fromTickSeq, ulong toTickSeq)
    {
        if (fromTickSeq > toTickSeq)
        {
            return;
        }

        MissingRange = MissingRange is { } current
            ? new TickSeqRange(Math.Min(current.FromTickSeq, fromTickSeq), Math.Max(current.ToTickSeq, toTickSeq))
            : new TickSeqRange(fromTickSeq, toTickSeq);
    }

    /// <summary>Truncates the range that could not be folded to end at T (a snapshot has no hits after T, so the range does not speak beyond T either).</summary>
    public void ClipMissingThrough(ulong tickSeq)
    {
        if (MissingRange is { } current && current.ToTickSeq > tickSeq)
        {
            MissingRange = current.FromTickSeq > tickSeq ? null : current with { ToTickSeq = tickSeq };
        }
    }

    /// <summary>Enumerates the statements that have a Latest Recorded Value in id order (to write the origin state of a Recording).</summary>
    public IEnumerable<(int StatementId, RecordedTraceValue Value)> EnumerateLatest()
    {
        for (var statementId = 0; statementId < _latestByStatement.Length; statementId++)
        {
            if (_latestByStatement[statementId] is { } value)
            {
                yield return (statementId, value);
            }
        }
    }

    /// <summary>Held statements. The immutable dictionary is replaced whole, so a reader that grabs the reference once can read a consistent state.</summary>
    public IReadOnlyDictionary<int, HeldStatement> Held => _held;

    /// <summary>Last wait per statement (finite or infinite WaitPoint). Replacement of an immutable dictionary, like held.</summary>
    public IReadOnlyDictionary<int, WaitedStatement> Waited => _waited;

    /// <summary>The current set (the set last switched to). null means it has never been reported yet.</summary>
    public ObservationSetRef? CurrentSet => _currentSet;

    /// <summary>Places the current set as of the start of the record (not made into a record, because it is not a switch). Does nothing if it is already known.</summary>
    public void StartWithCurrentSet(ObservationSetRef currentSet) => _currentSet ??= currentSet;

    /// <summary>Latest Recorded Value of the statement. null if not hit (including when no Tracepoint is set) or out of range.</summary>
    public RecordedTraceValue? LatestOf(int statementId)
        => (uint)statementId < (uint)_latestByStatement.Length ? _latestByStatement[statementId] : null;

    /// <summary>A copy to pass to a checkpoint or a snapshot.</summary>
    public ProjectTraceState Clone() => new(this);

    /// <summary>Creates from the window's origin state written in a Recording (Latest Recorded Value per statement, held, last wait). The caller removes the values of out-of-range statements beforehand.</summary>
    public static ProjectTraceState FromStart(
        int statementCount,
        IReadOnlyDictionary<int, RecordedTraceValue> latest,
        IReadOnlyDictionary<int, HeldStatement> held,
        IReadOnlyDictionary<int, WaitedStatement> waited,
        ObservationSetRef? currentSet = null)
    {
        var state = new ProjectTraceState(statementCount)
        {
            _held = held.Count == 0 ? NoHeld : held,
            _waited = waited.Count == 0 ? NoWaited : waited,
            _currentSet = currentSet,
        };

        foreach (var (statementId, value) in latest)
        {
            if ((uint)statementId < (uint)state._latestByStatement.Length)
            {
                state._latestByStatement[statementId] = value;
            }
        }

        return state;
    }

    /// <summary>Folds the Layer 2 facts of one tick. The increments of LIVE, the forward movement of seeking, and the window's origin state (evicted records) all go through this one implementation.</summary>
    /// <param name="changes">Where to collect the statements and values that changed in this tick (null means do not collect; not needed for the forward movement of seeking).</param>
    public void Apply(TraceTickRecord record, List<LatestTraceValueChange>? changes)
    {
        ApplyTraceHits(record, changes);
        ApplyWaitEnds(record);

        // held is replaced by the list the debuggee sent, not by adding and subtracting trace events (it does not go wrong even if a wait row is dropped)
        if (record.Held is { } held)
        {
            _held = held.Count == 0 ? NoHeld : held;
        }

        if (record.CurrentSet is { } currentSet)
        {
            _currentSet = currentSet;
        }
    }

    /// <summary>
    /// If a tick has multiple hits of the same statement, takes the last by number (to match the last row of the Trace Log).
    /// </summary>
    /// <remarks>
    /// Scans from the end and skips statements already written in this tick. "Already written" is known from the value's own TickSeq, so no temporary set is allocated per tick,
    /// and allocation stays at one <see cref="RecordedTraceValue"/> per updated statement (not proportional to the number of trace events even in the worst case of 4,096 trace events / tick).
    /// </remarks>
    private void ApplyTraceHits(TraceTickRecord record, List<LatestTraceValueChange>? changes)
    {
        var events = record.Events;
        for (var i = events.Count - 1; i >= 0; i--)
        {
            if (events[i] is not TraceHitEntry hit)
            {
                continue;
            }

            var statementId = hit.StatementId;
            if ((uint)statementId >= (uint)_latestByStatement.Length)
            {
                continue;
            }

            if (_latestByStatement[statementId]?.TickSeq == record.TickSeq)
            {
                continue;
            }

            var value = new RecordedTraceValue(record.TickSeq, hit);
            _latestByStatement[statementId] = value;
            changes?.Add(new LatestTraceValueChange(statementId, value));
        }
    }

    /// <summary>Folds the last waits. If the same statement finishes waiting several times in the same tick, takes the last by number; in a tick without wait ends, the dictionary is not rebuilt.</summary>
    private void ApplyWaitEnds(TraceTickRecord record)
    {
        Dictionary<int, WaitedStatement>? next = null;
        foreach (var traceEvent in record.Events)
        {
            if (traceEvent is not WaitEndEntry end || (uint)end.StatementId >= (uint)_latestByStatement.Length)
            {
                continue;
            }

            next ??= new Dictionary<int, WaitedStatement>(_waited);
            next[end.StatementId] = new WaitedStatement(end.StatementId, record.TickSeq, end.ThreadId, end.WaitedMs, end.At);
        }

        if (next != null)
        {
            _waited = next;
        }
    }
}
