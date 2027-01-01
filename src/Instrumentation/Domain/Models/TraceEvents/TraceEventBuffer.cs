using System;
using System.Collections.Generic;
using System.Threading;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;

/// <summary>Singleton aggregate (only one is created, at composition) that holds the trace events waiting to be sent (hits, wait starts and ends) in one sequence. It enforces as its own invariants that a number within the process is assigned on append, and that events over capacity are dropped and the drop count is reported honestly.</summary>
/// <remarks>
/// This is the only place that assigns numbers. The append order matches the number order, so the sequence is always in number order. Discarded trace events also take a number (a missing number is a dropped trace event).
/// For why all kinds are discarded at the same limit, see inspect-and-waitpoint.md「wait 実行事実の記録境界」.
/// </remarks>
[DomainRole(DomainRole.AggregateRoot)]
internal sealed class TraceEventBuffer
{
    public const int DefaultCapacity = 4096;

    private static readonly Dictionary<Guid, DroppedTraceEvents> EmptyDrops = new Dictionary<Guid, DroppedTraceEvents>();

    // Protects: the atomicity of numbering by _lastSeq and of append / drain on _records / _droppedSinceLastDrainByProject (keeps the number order and the sequence order the same).
    // Does not protect: _droppedCount (read and written with Interlocked, allowing statistics to be read outside the lock).
    // The type is object because of netstandard2.0 (the TFM exception in coding-standards-concurrency.md「lock の型と命名」).
    private readonly object _bufferGate = new object();
    private readonly int _capacity;
    private List<TraceEventRecord> _records;
    private ulong _lastSeq;
    private long _droppedCount;

    // Drops are counted per Project because the loss records on the debugger side are split into a file per Project.
    // Allocation and updates happen only on the drop path, so the cost of the success path (hot path) does not change.
    private Dictionary<Guid, DroppedTraceEvents> _droppedSinceLastDrainByProject = new Dictionary<Guid, DroppedTraceEvents>();

    public TraceEventBuffer()
        : this(DefaultCapacity)
    {
    }

    public TraceEventBuffer(int capacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be greater than zero.");
        }

        _capacity = capacity;
        _records = new List<TraceEventRecord>(capacity);
    }

    public long DroppedCount => Interlocked.Read(ref _droppedCount);

    /// <summary>Limit on the number of trace events that can be appended between drains.</summary>
    public int Capacity => _capacity;

    /// <summary>Assigns a number and appends. If over the limit, discards and counts it (the number is still taken).</summary>
    /// <returns>The assigned number (even when discarded).</returns>
    public ulong Append(TraceEventRecord record)
    {
        lock (_bufferGate)
        {
            var seq = ++_lastSeq;
            if (_records.Count >= _capacity)
            {
                Interlocked.Increment(ref _droppedCount);
                _droppedSinceLastDrainByProject[record.BuildId] = _droppedSinceLastDrainByProject.TryGetValue(record.BuildId, out var dropped)
                    ? new DroppedTraceEvents(dropped.Count + 1, dropped.FirstSeq)
                    : new DroppedTraceEvents(1, seq);
                return seq;
            }

            _records.Add(record.WithSeq(seq));
            return seq;
        }
    }

    public TraceEventDrainResult DrainAll()
    {
        lock (_bufferGate)
        {
            var droppedByProject = _droppedSinceLastDrainByProject;
            if (droppedByProject.Count == 0)
            {
                droppedByProject = EmptyDrops;
            }
            else
            {
                _droppedSinceLastDrainByProject = new Dictionary<Guid, DroppedTraceEvents>();
            }

            if (_records.Count == 0)
            {
                return new TraceEventDrainResult(new List<TraceEventRecord>(), droppedByProject);
            }

            var records = _records;
            _records = new List<TraceEventRecord>(_capacity);
            return new TraceEventDrainResult(records, droppedByProject);
        }
    }
}

/// <summary>Trace events discarded for one project between drains. What is discarded is one contiguous run at the end of the sequence, so no trace event of this project after <see cref="FirstSeq"/> arrives.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct DroppedTraceEvents
{
    public DroppedTraceEvents(long count, ulong firstSeq)
    {
        Count = count;
        FirstSeq = firstSeq;
    }

    public long Count { get; }

    public ulong FirstSeq { get; }
}

/// <summary>Output contract of DrainAll. The collected trace events (in number order), and the drops per Project between drains.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceEventDrainResult
{
    public TraceEventDrainResult(List<TraceEventRecord> records, IReadOnlyDictionary<Guid, DroppedTraceEvents> droppedByProject)
    {
        Records = records ?? throw new ArgumentNullException(nameof(records));
        DroppedByProject = droppedByProject ?? throw new ArgumentNullException(nameof(droppedByProject));
    }

    public List<TraceEventRecord> Records { get; }

    /// <summary>key = BuildId. Empty for a drain with no drops.</summary>
    public IReadOnlyDictionary<Guid, DroppedTraceEvents> DroppedByProject { get; }

    public long TotalDroppedCount
    {
        get
        {
            long total = 0;
            foreach (var pair in DroppedByProject)
            {
                total += pair.Value.Count;
            }

            return total;
        }
    }
}
