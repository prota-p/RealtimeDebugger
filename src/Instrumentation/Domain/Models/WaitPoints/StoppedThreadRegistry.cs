using System;
using System.Collections.Generic;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;

namespace RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;

/// <summary>Singleton aggregate (only one is created, at composition) that holds the list of threads now waiting at WaitPoint gates. Sent as a whole every tick; the material for held on the receiver.</summary>
/// <remarks>
/// For why "held" is sent as a state, not by adding and subtracting trace events, see inspect-and-waitpoint.md「wait 実行事実の記録境界」 (held is not mistaken even if a wait row is dropped).
/// The version advances on every change, and the sending side learns "the list changed" from the difference in version. A thread is in only one wait at a time (it does not advance while waiting).
/// </remarks>
[DomainRole(DomainRole.AggregateRoot)]
internal sealed class StoppedThreadRegistry
{
    // Protects: updates of _byThread and _version, and the consistency of the read that takes a snapshot. Wait starts and ends (which come from any thread) and the read by the sending side are on different threads.
    // The type is object because of netstandard2.0 (the TFM exception in coding-standards-concurrency.md「lock の型と命名」).
    private readonly object _registryGate = new object();
    private readonly Dictionary<int, StoppedThread> _byThread = new Dictionary<int, StoppedThread>();
    private long _version;

    public void Add(StoppedThread stoppedThread)
    {
        lock (_registryGate)
        {
            _byThread[stoppedThread.ThreadId] = stoppedThread;
            _version++;
        }
    }

    /// <summary>Removes the wait (identified by its start number) if it is in the list.</summary>
    public void Remove(int threadId, ulong startSeq)
    {
        lock (_registryGate)
        {
            if (_byThread.TryGetValue(threadId, out var current) && current.StartSeq == startSeq)
            {
                _byThread.Remove(threadId);
                _version++;
            }
        }
    }

    /// <summary>Snapshot of the current list (in the order of start numbers) and the version.</summary>
    public StoppedThreadSnapshot Snapshot()
    {
        lock (_registryGate)
        {
            if (_byThread.Count == 0)
            {
                return new StoppedThreadSnapshot(_version, Array.Empty<StoppedThread>());
            }

            var threads = new StoppedThread[_byThread.Count];
            _byThread.Values.CopyTo(threads, 0);
            Array.Sort(threads, (left, right) => left.StartSeq.CompareTo(right.StartSeq));
            return new StoppedThreadSnapshot(_version, threads);
        }
    }
}

/// <summary>One thread held in a wait.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct StoppedThread
{
    public StoppedThread(Guid buildId, int statementId, int threadId, long monotonicSince, int limitMilliseconds, ulong startSeq, ExecutionNode? executionNode)
    {
        BuildId = buildId;
        StatementId = statementId;
        ThreadId = threadId;
        MonotonicSince = monotonicSince;
        LimitMilliseconds = limitMilliseconds;
        StartSeq = startSeq;
        ExecutionNode = executionNode;
    }

    public Guid BuildId { get; }

    public int StatementId { get; }

    public int ThreadId { get; }

    /// <summary>Monotonic clock value at which the wait started.</summary>
    public long MonotonicSince { get; }

    /// <summary>Limit (ms). Indefinite is <see cref="System.Threading.Timeout.Infinite"/>.</summary>
    public int LimitMilliseconds { get; }

    /// <summary>Number of the wait start trace event.</summary>
    public ulong StartSeq { get; }

    /// <summary>The Execution Node that was executing on that thread when the wait started. No node is null or the root.</summary>
    public ExecutionNode? ExecutionNode { get; }
}

/// <summary>Snapshot of the list and its version.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct StoppedThreadSnapshot
{
    public StoppedThreadSnapshot(long version, IReadOnlyList<StoppedThread> threads)
    {
        Version = version;
        Threads = threads;
    }

    /// <summary>Version that advances every time the list changes (0 means it has never changed).</summary>
    public long Version { get; }

    public IReadOnlyList<StoppedThread> Threads { get; }
}
