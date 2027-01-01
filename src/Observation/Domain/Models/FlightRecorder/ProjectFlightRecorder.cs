using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.Messages.Encoding;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Flight Recorder per project. Holds Layer 1 (a ring of Activity Diffs + the Baseline) and Layer 2 (a ring of Trace Tick Records) in one tick window, and has Read Ports for a tick range and for tick T. ObservedProject (live) and OpenedRecording (restored) each hold one, and it is not exposed outside the module.</summary>
/// <remarks>
/// The only writer is the tick consumer thread, which excludes the readers (the Capture family) by a lock (Record is normally uncontended). For the amounts retained, see observation-store.md「各モジュールが保持するデータと量」.
/// "Current accumulation = Baseline + folding of the diffs in the ring" always holds. The Layer 2 window follows Layer 1, and additionally discards from the oldest at its own memory limit, folding into the origin state of the window.
/// Ticks without hits do not use a slot (because this is a sparse sequence whose rows have a TickSeq).
/// </remarks>
[DomainRole(DomainRole.Entity)]
internal sealed class ProjectFlightRecorder
{
    // Protects: consistent reads and writes of the rings of both layers, the Baseline, and the checkpoint list (mutual exclusion of Record and Capture).
    private readonly Lock _gate = new();

    // index = statementId. Value = last hit TickSeq as of the head of the ring (immediately before the oldest retained diff). 0 is the sentinel = not executed.
    private readonly ulong[] _baseline;
    private readonly RingBuffer<ActivityDiff> _ring;
    private readonly int _statementCount;

    // The point in time the Baseline represents (the tick of the last evicted diff). 0 = nothing evicted (the Baseline is empty = the start of the run).
    private ulong _baselineTickSeq;

    private readonly RingBuffer<TraceTickRecord> _traceRing;
    private readonly long _traceMemoryLimitBytes;
    private long _traceBytes;

    // The Layer 2 record is complete from this tick onward (anything earlier is outside the Layer 1 window or was evicted by its own limit). 0 = complete from the start of the run.
    private ulong _traceRetainedFromTickSeq;

    // Current value of the derived state of Layer 2 (Latest Recorded Values, held, last waits). Each arriving tick is folded on the spot, so ring eviction does not erase it.
    private ProjectTraceState _currentTrace;

    // Derived state (Latest Recorded Values, held, last waits) as of the origin of the Layer 2 window (_traceRetainedFromTickSeq - 1). Evicted records are folded in (the same idea as the Layer 1 Baseline).
    // This is so that a snapshot does not say "absent" for the value of a statement last executed before the edge of the window, or for a WaitPoint held since before the edge of the window.
    private ProjectTraceState _traceBaseline;

    // The last tick among the records folded into the origin state (0 = nothing folded). All discarded records are at or before this, so if T is at or after this, folding from the origin state loses nothing.
    private ulong _traceBaselineFoldedThroughTickSeq;

    // The last tick among those records that have hits. The only hits that cannot be folded into Latest Recorded Values are those discarded at or before this (a record with only waits does not change values).
    private ulong _traceBaselineHitsFoldedThroughTickSeq;

    // Checkpoints at a fixed interval (ticks). Oldest first. 0 = none placed.
    private readonly int _checkpointIntervalTicks;
    private readonly List<FlightRecorderCheckpoint> _checkpoints = [];
    private long _lastCheckpointBucket = -1;

    public ProjectFlightRecorder(int statementCount, FlightRecorderRetention retention)
    {
        _statementCount = Math.Max(statementCount, 0);
        _baseline = new ulong[_statementCount];
        _ring = new RingBuffer<ActivityDiff>(ComputeEffectiveCapacity(_statementCount, retention));

        // The tick window is shared with Layer 1, so the number of Layer 2 slots also matches the effective capacity of Layer 1.
        _traceRing = new RingBuffer<TraceTickRecord>(_ring.Capacity);
        _traceMemoryLimitBytes = Math.Max(retention.TraceMemoryLimitBytes, 0);
        _checkpointIntervalTicks = Math.Max(retention.CheckpointIntervalTicks, 0);
        _currentTrace = new ProjectTraceState(_statementCount);
        _traceBaseline = new ProjectTraceState(_statementCount);
    }

    /// <summary>Latest Recorded Value of the statement (current value). null if not hit or out of range. Remains independently of the ring's window.</summary>
    public RecordedTraceValue? CurrentLatestTraceOf(int statementId)
    {
        lock (_gate)
        {
            return _currentTrace.LatestOf(statementId);
        }
    }

    /// <summary>Statements now held at a WaitPoint, finite or infinite (current value). An immutable dictionary, so a reader that grabs the reference once can read a consistent state.</summary>
    public IReadOnlyDictionary<int, HeldStatement> CurrentHeld
    {
        get
        {
            lock (_gate)
            {
                return _currentTrace.Held;
            }
        }
    }

    /// <summary>The current set (current value; the set last switched to). null means it has never been reported yet.</summary>
    public ObservationSetRef? CurrentSet
    {
        get
        {
            lock (_gate)
            {
                return _currentTrace.CurrentSet;
            }
        }
    }

    /// <summary>Last wait per statement (current value). An immutable dictionary like held, so a reader that grabs the reference once can read a consistent state.</summary>
    public IReadOnlyDictionary<int, WaitedStatement> CurrentWaited
    {
        get
        {
            lock (_gate)
            {
                return _currentTrace.Waited;
            }
        }
    }

    /// <summary>Number of Activity Diffs the ring can retain. The effective value after truncation by the memory limit (safeguard). The number of Trace Tick Record slots is the same.</summary>
    public int Capacity => _ring.Capacity;

    /// <summary>For the Recording read codec, assembles a read-only recorder from the restored two layers and boundaries.</summary>
    /// <param name="traceBaselineTickSeq">The point in time the origin state (<paramref name="traceBaseline"/>) represents. The end of the gaps if there are any; otherwise the point in time of the Layer 1 Baseline.</param>
    /// <remarks>
    /// Created with a capacity that fits all records, and replayed in one pass through the existing Record path (no eviction happens).
    /// This makes the placement of checkpoints and the semantics of the three Capture ports identical to live (round-trip identity is guaranteed by structure).
    /// </remarks>
    public static ProjectFlightRecorder Restore(
        int statementCount,
        int checkpointIntervalTicks,
        ulong[] baseline,
        ulong baselineTickSeq,
        ulong traceRetainedFromTickSeq,
        ProjectTraceState traceBaseline,
        ulong traceBaselineTickSeq,
        IReadOnlyList<ActivityDiff> diffs,
        IReadOnlyList<TraceTickRecord> traceRecords)
    {
        var recorder = new ProjectFlightRecorder(statementCount, new FlightRecorderRetention(
            Math.Max(Math.Max(diffs.Count, traceRecords.Count), 1),
            long.MaxValue,
            long.MaxValue,
            checkpointIntervalTicks));
        Array.Copy(baseline, recorder._baseline, Math.Min(baseline.Length, recorder._baseline.Length));
        recorder._baselineTickSeq = baselineTickSeq;
        recorder._traceRetainedFromTickSeq = traceRetainedFromTickSeq;

        // Latest Recorded Values, held, and last waits from before the range start from the origin state written in the Recording (replaying from empty would lose them for the whole period).
        // The origin state is as of the origin of the Layer 2 window, so if there is a range Layer 2 discarded by its own limit (gaps), it is later than the Layer 1 origin.
        // While replaying that range, the origin state is not used (using it would show future values). Hits in the range are marked as not foldable, and on leaving the range the state is switched to the origin state.
        recorder._traceBaseline = traceBaseline.Clone();
        recorder._traceBaselineFoldedThroughTickSeq = traceBaselineTickSeq;
        recorder._traceBaselineHitsFoldedThroughTickSeq = traceBaselineTickSeq;
        var switchToBaselineAfter = traceBaselineTickSeq > baselineTickSeq ? traceBaselineTickSeq : (ulong?)null;
        if (switchToBaselineAfter is { } gapEnd)
        {
            recorder._currentTrace = new ProjectTraceState(recorder._statementCount);
            recorder._currentTrace.MarkMissing(1, gapEnd);
        }
        else
        {
            recorder._currentTrace = traceBaseline.Clone();
        }

        // Replay both layers alternately in ascending tick order (checkpoints are placed "immediately before the first record of tick S", so this makes the same arrival order as live).
        var diffIndex = 0;
        var traceIndex = 0;
        while (diffIndex < diffs.Count || traceIndex < traceRecords.Count)
        {
            var nextDiffTick = diffIndex < diffs.Count ? diffs[diffIndex].TickSeq : ulong.MaxValue;
            var nextTraceTick = traceIndex < traceRecords.Count ? traceRecords[traceIndex].TickSeq : ulong.MaxValue;
            if (switchToBaselineAfter is { } switchAfter && Math.Min(nextDiffTick, nextTraceTick) > switchAfter)
            {
                recorder._currentTrace = traceBaseline.Clone();
                switchToBaselineAfter = null;
            }

            if (nextDiffTick <= nextTraceTick)
            {
                var diff = diffs[diffIndex++];
                recorder.Record(diff.ExecutedBitWords, diff.TickSeq, diff.TickAt);
            }
            else
            {
                var record = traceRecords[traceIndex++];
                recorder.RecordTraceTick(record.TickSeq, record.TickAt, record.Events, record.Losses, record.Held, record.CurrentSet);
            }
        }

        if (switchToBaselineAfter != null)
        {
            recorder._currentTrace = traceBaseline.Clone();
        }

        return recorder;
    }

    // Folds a record discarded from the window into the origin state (all of held, last waits, and Latest Recorded Values).
    private void FoldIntoTraceBaseline(TraceTickRecord record)
    {
        _traceBaseline.Apply(record, changes: null);
        _traceBaselineFoldedThroughTickSeq = Math.Max(_traceBaselineFoldedThroughTickSeq, record.TickSeq);
        if (HasHit(record.Events))
        {
            _traceBaselineHitsFoldedThroughTickSeq = Math.Max(_traceBaselineHitsFoldedThroughTickSeq, record.TickSeq);
        }
    }

    private static bool HasHit(IReadOnlyList<TraceEventEntry> events)
    {
        for (var i = 0; i < events.Count; i++)
        {
            if (events[i] is TraceHitEntry)
            {
                return true;
            }
        }

        return false;
    }

    public int Count => _ring.Count;

    public int TraceCount => _traceRing.Count;

    /// <summary>Estimated number of bytes of memory the Layer 2 ring currently occupies.</summary>
    public long TraceBytes
    {
        get
        {
            lock (_gate)
            {
                return _traceBytes;
            }
        }
    }

    /// <summary>Tick of the oldest Trace Tick Record still held. null if there is none. Used by the run's table of Execution Nodes to discard nodes that are not reached from any hit.</summary>
    public ulong? OldestTraceTickSeq
    {
        get
        {
            lock (_gate)
            {
                return _traceRing.TryPeekOldest(out var oldest) ? oldest.TickSeq : null;
            }
        }
    }

    /// <summary>The present range one can go back to with values (the Read Port for `Observation Usage`). Can be called from any thread.</summary>
    /// <returns>
    /// From: time of the oldest tick with execution for which the value record is complete (null if none). ShortenedByTraceLimit: the value record is shorter than the Layer 1 window because of its own limit (memory).
    /// IsFull: the window is full. Capacity: number of ticks of the window. TraceBytes, TraceMemoryLimitBytes: estimated memory used by the value record, and its limit.
    /// </returns>
    internal (DateTimeOffset? From, bool ShortenedByTraceLimit, bool IsFull, int Capacity, long TraceBytes, long TraceMemoryLimitBytes) CaptureSeekBackRange()
    {
        lock (_gate)
        {
            DateTimeOffset? from = null;
            var shortened = false;
            var isFirst = true;
            foreach (var diff in _ring.EnumerateOldestFirst())
            {
                if (isFirst)
                {
                    shortened = _traceRetainedFromTickSeq > diff.TickSeq;
                    isFirst = false;
                }

                if (diff.TickSeq >= _traceRetainedFromTickSeq)
                {
                    from = diff.TickAt;
                    break;
                }
            }

            return (from, shortened, _ring.Capacity > 0 && _ring.Count == _ring.Capacity, _ring.Capacity, _traceBytes, _traceMemoryLimitBytes);
        }
    }

    public int CheckpointCount
    {
        get
        {
            lock (_gate)
            {
                return _checkpoints.Count;
            }
        }
    }

    /// <summary>Estimated number of bytes of memory the checkpoints occupy.</summary>
    public long CheckpointBytes
    {
        get
        {
            lock (_gate)
            {
                return _checkpoints.Sum(checkpoint => checkpoint.EstimatedBytes);
            }
        }
    }

    private static int ComputeEffectiveCapacity(int statementCount, FlightRecorderRetention retention)
    {
        var ringTicks = Math.Max(retention.RingTicks, 0);
        if (ringTicks == 0 || statementCount == 0)
        {
            return ringTicks;
        }

        // Estimated bytes of one Activity Diff (bit word array + real time + the equivalent of an object header). An approximation that favors determinism over exactness, because it is for a safeguard check.
        long bytesPerDiff = ((long)StatementFlagBuffer.WordCountOf(statementCount) * sizeof(int)) + 64;
        var byMemory = Math.Clamp(retention.MemoryLimitBytes / bytesPerDiff, 0, int.MaxValue);
        return (int)Math.Min(ringTicks, byMemory);
    }

    public void Record(IReadOnlyList<int> executedBitWords, ulong tickSeq, DateTimeOffset timestamp)
    {
        // Even if the received sequence is longer than the Map, look at and copy only up to the Map's word count (the ring's capacity is estimated with this word count).
        var wordCount = Math.Min(executedBitWords.Count, StatementFlagBuffer.WordCountOf(_statementCount));
        if (!HasAnySetBit(executedBitWords, wordCount))
        {
            return;
        }

        var diff = new ActivityDiff(tickSeq, timestamp, CopyWords(executedBitWords, wordCount));
        lock (_gate)
        {
            if (_ring.Capacity == 0)
            {
                // The window size is 0 (the memory limit does not fit even one diff). History cannot be kept, but fold it into the Baseline as if evicted immediately,
                // and advance the boundary to the latest (do not claim "complete from the start" when nothing is kept).
                FoldIntoBaseline(diff);
                _baselineTickSeq = tickSeq;
                return;
            }

            PlaceCheckpointBeforeTick(tickSeq);

            var evicted = _ring.Add(diff);
            if (evicted != null)
            {
                FoldIntoBaseline(evicted);
                _baselineTickSeq = evicted.TickSeq;

                // The ring is full after an eviction, so there is always an oldest one. Make Layer 2 and the checkpoints follow that window.
                _ring.TryPeekOldest(out var oldestRetained);
                PruneTraceRecordsBefore(oldestRetained!.TickSeq);
                _checkpoints.RemoveAll(checkpoint => checkpoint.TickSeq < evicted.TickSeq);
            }
        }
    }

    /// <summary>Folds the Layer 2 record of this tick into the current value and records it in the ring. Must be called in the same window and by the same writer as the Layer 1 Record. A tick where everything is empty does not consume a slot.</summary>
    /// <param name="held">The held list that arrived in this tick (per statement). null for a tick in which no list arrived. Not put in the record if it is the same as the current held.</param>
    /// <param name="currentSet">The current set as of when this tick was processed. null means unknown. One reported for the first time is placed as the starting state of the record; it is put in the record only when the id changes (a change of the name alone is not a switch).</param>
    /// <returns>The statements whose Latest Recorded Value changed in this tick, and the values (the difference carried in the tick update). Statements are not duplicated, and the order is not guaranteed.</returns>
    public IReadOnlyList<LatestTraceValueChange> RecordTraceTick(
        ulong tickSeq,
        DateTimeOffset timestamp,
        IReadOnlyList<TraceEventEntry> events,
        IReadOnlyList<ObservationLossEntry> losses,
        IReadOnlyDictionary<int, HeldStatement>? held = null,
        ObservationSetRef? currentSet = null)
    {
        lock (_gate)
        {
            if (currentSet != null && _currentTrace.CurrentSet == null)
            {
                // A current set reported for the first time is the starting state of the record (not a switch). It is not made into a record but placed in the current value, the window's origin, and the checkpoints so far
                _currentTrace.StartWithCurrentSet(currentSet);
                _traceBaseline.StartWithCurrentSet(currentSet);
                foreach (var checkpoint in _checkpoints)
                {
                    checkpoint.TraceState.StartWithCurrentSet(currentSet);
                }

                currentSet = null;
            }
            else if (currentSet != null && currentSet.SetId == _currentTrace.CurrentSet!.SetId)
            {
                currentSet = null;
            }

            if (held != null && HeldEquality.AreSame(held, _currentTrace.Held))
            {
                held = null;
            }
        }

        if (events.Count == 0 && losses.Count == 0 && held == null && currentSet == null)
        {
            return [];
        }

        var record = new TraceTickRecord(tickSeq, timestamp, events, losses, held, currentSet);
        var changes = HasHit(events) ? new List<LatestTraceValueChange>() : null;
        lock (_gate)
        {
            PlaceCheckpointBeforeTick(tickSeq);

            // The current value is folded independently of whether there is history (Latest Recorded Values and held remain even if the ring is disabled).
            _currentTrace.Apply(record, changes);

            if (_traceRing.Capacity == 0)
            {
                // History cannot be kept, so fold it into the origin state as if evicted immediately, and advance the boundary.
                FoldIntoTraceBaseline(record);
                _traceRetainedFromTickSeq = Math.Max(_traceRetainedFromTickSeq, tickSeq + 1);
                return (IReadOnlyList<LatestTraceValueChange>?)changes ?? [];
            }

            var evicted = _traceRing.Add(record);
            _traceBytes += record.EstimatedBytes;
            if (evicted != null)
            {
                DropTraceRecord(evicted);
            }

            // The memory limit is treated as a strict limit (even a record just added is discarded if it exceeds the limit by itself).
            while (_traceBytes > _traceMemoryLimitBytes && _traceRing.TryRemoveOldest(out var oldest))
            {
                DropTraceRecord(oldest);
            }
        }

        return (IReadOnlyList<LatestTraceValueChange>?)changes ?? [];
    }

    /// <summary>Takes a point-in-time copy of the history of both layers at the same moment (the input of Freeze). Can be called from any thread.</summary>
    public FlightRecorderHistory Capture()
    {
        lock (_gate)
        {
            return new FlightRecorderHistory(
                [.. _baseline],
                [.. _ring.EnumerateOldestFirst()],
                [.. _traceRing.EnumerateOldestFirst()],
                _traceRetainedFromTickSeq,
                _traceBaseline.Clone(),
                _baselineTickSeq,
                _statementCount);
        }
    }

    /// <summary>Takes the Activity Diffs contained in [fromTickSeq, toTickSeq] and the retention boundaries at the same moment (the Read Port for the UI's Timeline and for AI). Can be called from any thread.</summary>
    public ActivityTickHistory CaptureActivityTickHistory(ulong fromTickSeq, ulong toTickSeq)
    {
        lock (_gate)
        {
            var diffs = new List<ActivityDiff>();
            foreach (var diff in _ring.EnumerateOldestFirst())
            {
                // The ring is in ascending tick order, so stop once past the range.
                if (diff.TickSeq > toTickSeq)
                {
                    break;
                }

                if (diff.TickSeq >= fromTickSeq)
                {
                    diffs.Add(diff);
                }
            }

            return new ActivityTickHistory(fromTickSeq, toTickSeq, diffs, ActivityRetainedFromTickSeqUnderLock(), LatestObservedTickSeqUnderLock(), _ring.Capacity);
        }
    }

    /// <summary>Takes the Trace Tick Records contained in [fromTickSeq, toTickSeq] and the retention boundaries at the same moment (the Read Port for the UI's Trace Log). Can be called from any thread.</summary>
    public TraceTickHistory CaptureTraceTickHistory(ulong fromTickSeq, ulong toTickSeq)
    {
        lock (_gate)
        {
            var records = new List<TraceTickRecord>();
            foreach (var record in _traceRing.EnumerateOldestFirst())
            {
                // The ring is in ascending tick order, so stop once past the range.
                if (record.TickSeq > toTickSeq)
                {
                    break;
                }

                if (record.TickSeq >= fromTickSeq)
                {
                    records.Add(record);
                }
            }

            return new TraceTickHistory(fromTickSeq, toTickSeq, records, _traceRetainedFromTickSeq, LatestObservedTickSeqUnderLock());
        }
    }

    /// <summary>For the HTTP range response, takes the reads of both layers at the same moment.</summary>
    internal (ActivityTickHistory Activity, TraceTickHistory Trace) CaptureObservationRecords(ulong fromTickSeq, ulong toTickSeq)
    {
        lock (_gate)
        {
            // Monitor is reentrant. Call the two existing ports while holding the same gate, which guarantees that no tick advances between the layers.
            return (
                CaptureActivityTickHistory(fromTickSeq, toTickSeq),
                CaptureTraceTickHistory(fromTickSeq, toTickSeq));
        }
    }

    /// <summary>Builds the Observation Snapshot as of tick T (the accumulation of both layers + the records of T). null if T is before the Baseline (outside the window). Can be called from any thread.</summary>
    /// <remarks>
    /// Folds forward to T: Layer 1 from the latest checkpoint at or before T (the Baseline if none), and Layer 2 from the newer, at or before T, of that checkpoint and the window's origin state.
    /// If T is after the latest tick, the result is the same as the current accumulation. If records after the Layer 2 origin were discarded (T is inside a range that only Layer 2 discarded),
    /// the range that could not be folded is marked in the snapshot (the Latest Recorded Value of a statement whose last hit is in that range is "unknown").
    /// </remarks>
    public ObservationSnapshot? CaptureSnapshot(ulong tickSeq)
    {
        lock (_gate)
        {
            if (tickSeq < _baselineTickSeq)
            {
                return null;
            }

            var checkpoint = LatestCheckpointAtOrBeforeUnderLock(tickSeq);
            ulong[] lastHit = checkpoint != null ? [.. checkpoint.LastHitByStatement] : [.. _baseline];
            var activity = FoldActivityUnderLock(lastHit, checkpoint?.TickSeq ?? _baselineTickSeq, tickSeq);

            ProjectTraceState traceState;
            ulong traceFoldFromExclusive;
            var traceBaselineAt = _traceBaselineFoldedThroughTickSeq;
            if (tickSeq >= traceBaselineAt && (checkpoint == null || checkpoint.TickSeq < traceBaselineAt))
            {
                // The window's origin state has folded in every record discarded from the window, so folding from there loses nothing.
                traceState = _traceBaseline.Clone();
                traceFoldFromExclusive = traceBaselineAt;
            }
            else if (checkpoint != null)
            {
                traceState = checkpoint.TraceState.Clone();
                traceFoldFromExclusive = checkpoint.TickSeq;
            }
            else
            {
                // T is inside a range that only Layer 2 discarded, and there is no checkpoint before it either: the discarded records cannot be used (they are folded together with future ones).
                traceState = new ProjectTraceState(_statementCount);
                traceFoldFromExclusive = 0;
            }

            // If records with hits after the starting point were discarded, the hits in that range (up to T) cannot be folded.
            var hitsDroppedThrough = _traceBaselineHitsFoldedThroughTickSeq;
            if (traceFoldFromExclusive < traceBaselineAt && hitsDroppedThrough > traceFoldFromExclusive)
            {
                traceState.MarkMissing(traceFoldFromExclusive + 1, Math.Min(hitsDroppedThrough, tickSeq));
            }

            traceState.ClipMissingThrough(tickSeq);
            var trace = FoldTraceUnderLock(traceState, traceFoldFromExclusive, tickSeq);
            return new ObservationSnapshot(tickSeq, lastHit, traceState, activity, trace, LatestObservedTickSeqUnderLock());
        }
    }

    /// <summary>For the HTTP snapshot response, takes the retention boundaries and the snapshot at the same moment.</summary>
    internal (ulong RetainedFromTickSeq, ulong LatestObservedTickSeq, ObservationSnapshot? Snapshot) CaptureSnapshotWithBoundary(ulong tickSeq)
    {
        lock (_gate)
        {
            return (ActivityRetainedFromTickSeqUnderLock(), LatestObservedTickSeqUnderLock(), CaptureSnapshot(tickSeq));
        }
    }

    // Immediately before the first record of tick S = with the accumulation as of S-1, places one checkpoint per fixed interval (bucket).
    private void PlaceCheckpointBeforeTick(ulong tickSeq)
    {
        if (_checkpointIntervalTicks == 0 || tickSeq == 0)
        {
            return;
        }

        var at = tickSeq - 1;
        var bucket = (long)(at / (ulong)_checkpointIntervalTicks);
        if (bucket <= _lastCheckpointBucket)
        {
            return;
        }

        _lastCheckpointBucket = bucket;
        if (_ring.Count == 0 && _traceRing.Count == 0)
        {
            return;
        }

        var previous = _checkpoints.Count > 0 ? _checkpoints[^1] : null;
        ulong[] lastHit;
        ulong foldFromExclusive;
        if (previous != null)
        {
            lastHit = [.. previous.LastHitByStatement];
            foldFromExclusive = previous.TickSeq;
        }
        else
        {
            lastHit = [.. _baseline];
            foldFromExclusive = _baselineTickSeq;
        }

        // The Layer 1 accumulation exists only here (in the history), so fold it forward. For Layer 2, copying the current value is enough
        // (this method is called before the records of tick S, so the current value = the state as of S-1).
        FoldActivityUnderLock(lastHit, foldFromExclusive, at);
        _checkpoints.Add(new FlightRecorderCheckpoint(at, lastHit, _currentTrace.Clone()));
    }

    // Folds the diffs of (fromExclusive, to] and returns the Layer 1 record of to itself.
    private ActivityDiff? FoldActivityUnderLock(ulong[] lastHit, ulong fromExclusive, ulong to)
    {
        ActivityDiff? activityAtTo = null;
        foreach (var diff in _ring.EnumerateOldestFirst())
        {
            if (diff.TickSeq > to)
            {
                break;
            }

            // If the starting point (checkpoint) is to itself, the accumulation is already folded, and only the record of to is picked up.
            if (diff.TickSeq == to)
            {
                activityAtTo = diff;
            }

            if (diff.TickSeq <= fromExclusive)
            {
                continue;
            }

            foreach (var statementId in StatementFlagBuffer.EnumerateSetBits(diff.ExecutedBitWords, _statementCount))
            {
                lastHit[statementId] = diff.TickSeq;
            }
        }

        return activityAtTo;
    }

    // Folds the records of (fromExclusive, to] and returns the Layer 2 record of to itself.
    private TraceTickRecord? FoldTraceUnderLock(ProjectTraceState trace, ulong fromExclusive, ulong to)
    {
        TraceTickRecord? traceAtTo = null;
        foreach (var record in _traceRing.EnumerateOldestFirst())
        {
            if (record.TickSeq > to)
            {
                break;
            }

            if (record.TickSeq == to)
            {
                traceAtTo = record;
            }

            if (record.TickSeq <= fromExclusive)
            {
                continue;
            }

            // Folding has a single implementation, ProjectTraceState.Apply (the same function as the LIVE increments).
            trace.Apply(record, changes: null);
        }

        return traceAtTo;
    }

    private FlightRecorderCheckpoint? LatestCheckpointAtOrBeforeUnderLock(ulong tickSeq)
    {
        for (var i = _checkpoints.Count - 1; i >= 0; i--)
        {
            if (_checkpoints[i].TickSeq <= tickSeq)
            {
                return _checkpoints[i];
            }
        }

        return null;
    }

    // The per-tick Layer 1 record is complete from this tick onward (from the tick after the evicted diff).
    private ulong ActivityRetainedFromTickSeqUnderLock() => _baselineTickSeq == 0 ? 0 : _baselineTickSeq + 1;

    // The newer tick of the two layers. The writer records in tick order, so looking at the tail of each ring is enough.
    private ulong LatestObservedTickSeqUnderLock()
    {
        ulong latest = 0;
        foreach (var diff in _ring.EnumerateOldestFirst())
        {
            latest = diff.TickSeq;
        }

        foreach (var record in _traceRing.EnumerateOldestFirst())
        {
            latest = Math.Max(latest, record.TickSeq);
        }

        return latest;
    }

    /// <summary>
    /// This record starts at tick <paramref name="firstTickSeq"/>, and this debugger has not received anything earlier (it was sent to another debugger, or lost).
    /// Places the window's boundary at the first tick (does not claim "complete from the start" when it holds nothing). Takes effect only when nothing has been recorded yet.
    /// </summary>
    /// <remarks>The origin of held stays empty: the debuggee releases all waiters when its connection to the debugger is cut (fail-open), so nothing is held at the time of reconnection.</remarks>
    public void MarkStartsAt(ulong firstTickSeq)
    {
        if (firstTickSeq == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (_ring.Count > 0 || _traceRing.Count > 0 || _baselineTickSeq != 0)
            {
                return;
            }

            _baselineTickSeq = firstTickSeq - 1;
            _traceRetainedFromTickSeq = Math.Max(_traceRetainedFromTickSeq, firstTickSeq);
        }
    }

    public ulong GetBaselineLastHitSeq(int statementId)
    {
        lock (_gate)
        {
            return (uint)statementId < (uint)_baseline.Length ? _baseline[statementId] : 0;
        }
    }

    private void FoldIntoBaseline(ActivityDiff evicted)
    {
        foreach (var statementId in StatementFlagBuffer.EnumerateSetBits(evicted.ExecutedBitWords, _statementCount))
        {
            _baseline[statementId] = evicted.TickSeq;
        }
    }

    // Discards Layer 2 records that have left the Layer 1 window. The boundary just aligns with the head of the window and does not become a loss (a hole inside the window).
    private void PruneTraceRecordsBefore(ulong oldestRetainedTickSeq)
    {
        while (_traceRing.TryPeekOldest(out var oldest) && oldest.TickSeq < oldestRetainedTickSeq)
        {
            _traceRing.TryRemoveOldest(out _);
            _traceBytes -= oldest.EstimatedBytes;
            FoldIntoTraceBaseline(oldest);
        }

        _traceRetainedFromTickSeq = Math.Max(_traceRetainedFromTickSeq, oldestRetainedTickSeq);
    }

    // Eviction by Layer 2's own limits (capacity, memory). When the boundary advances past the head of the Layer 1 window, it becomes the gaps of Freeze (a loss inside the window).
    private void DropTraceRecord(TraceTickRecord evicted)
    {
        _traceBytes -= evicted.EstimatedBytes;
        FoldIntoTraceBaseline(evicted);
        _traceRetainedFromTickSeq = Math.Max(_traceRetainedFromTickSeq, evicted.TickSeq + 1);
    }

    private static bool HasAnySetBit(IReadOnlyList<int> words, int wordCount)
    {
        for (var i = 0; i < wordCount; i++)
        {
            if (words[i] != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static int[] CopyWords(IReadOnlyList<int> words, int wordCount)
    {
        var copy = new int[wordCount];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = words[i];
        }

        return copy;
    }
}
