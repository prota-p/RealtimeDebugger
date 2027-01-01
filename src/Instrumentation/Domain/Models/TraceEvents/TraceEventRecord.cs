using System;
using System.Collections.Generic;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;

/// <summary>Kind of a trace event.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum TraceEventKind
{
    /// <summary>A hit of a Tracepoint.</summary>
    Hit,

    /// <summary>A thread started waiting at a WaitPoint gate.</summary>
    WaitStart,

    /// <summary>The thread left the gate.</summary>
    WaitEnd,
}

/// <summary>One trace event waiting to be sent (a hit, or a wait start or end). <see cref="TraceEventBuffer"/> assigns the number on append.</summary>
/// <remarks>The time is held as the monotonic clock value (Stopwatch timestamp), and conversion to wall clock happens at flush (the wall clock is never read on the hot path).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceEventRecord
{
    private static readonly IReadOnlyList<TraceValueNode> NoVariables = Array.Empty<TraceValueNode>();

    private TraceEventRecord(
        TraceEventKind kind,
        ulong seq,
        Guid buildId,
        int statementId,
        int threadId,
        long monotonicTimestamp,
        ExecutionNode? executionNode,
        IReadOnlyList<TraceValueNode> variables,
        int localCount,
        int[]? watchLocalIndexes,
        int limitMilliseconds,
        WaitEndCause endCause,
        int waitedMilliseconds,
        long captureTicks = 0,
        bool localsNotRecorded = false)
    {
        LocalsNotRecorded = localsNotRecorded;
        CaptureTicks = captureTicks;
        Kind = kind;
        Seq = seq;
        BuildId = buildId;
        StatementId = statementId;
        ThreadId = threadId;
        MonotonicTimestamp = monotonicTimestamp;
        ExecutionNode = executionNode;
        Variables = variables;
        LocalCount = localCount;
        WatchLocalIndexes = watchLocalIndexes;
        LimitMilliseconds = limitMilliseconds;
        EndCause = endCause;
        WaitedMilliseconds = waitedMilliseconds;
    }

    /// <summary>Turns a captured hit into a trace event (the node is the one set by the appending side).</summary>
    public static TraceEventRecord Hit(in TraceHitRecord hit)
        => new TraceEventRecord(
            TraceEventKind.Hit, 0, hit.BuildId, hit.StatementId, hit.ThreadId, hit.MonotonicTimestamp, hit.ExecutionNode, hit.Variables, hit.LocalCount, hit.WatchLocalIndexes, 0, default, 0, hit.CaptureTicks, hit.LocalsNotRecorded);

    /// <summary>A wait start. <paramref name="limitMilliseconds"/> is the limit; indefinite is <see cref="System.Threading.Timeout.Infinite"/>.</summary>
    public static TraceEventRecord WaitStart(
        Guid buildId, int statementId, int threadId, long monotonicTimestamp, int limitMilliseconds, ExecutionNode? executionNode)
        => new TraceEventRecord(
            TraceEventKind.WaitStart, 0, buildId, statementId, threadId, monotonicTimestamp, executionNode, NoVariables, 0, null, limitMilliseconds, default, 0);

    /// <summary>
    /// A wait end. <paramref name="waitedMilliseconds"/> is the time actually waited (not the configured value).
    /// <paramref name="limitMilliseconds"/> is the limit of the wait that ended, the same value as at the start (indefinite is <see cref="System.Threading.Timeout.Infinite"/>).
    /// </summary>
    public static TraceEventRecord WaitEnd(
        Guid buildId, int statementId, int threadId, long monotonicTimestamp, WaitEndCause endCause, int waitedMilliseconds, int limitMilliseconds, ExecutionNode? executionNode)
        => new TraceEventRecord(
            TraceEventKind.WaitEnd, 0, buildId, statementId, threadId, monotonicTimestamp, executionNode, NoVariables, 0, null, limitMilliseconds, endCause, waitedMilliseconds);

    /// <summary>A copy with the number set (used only by <see cref="TraceEventBuffer"/>).</summary>
    public TraceEventRecord WithSeq(ulong seq)
        => new TraceEventRecord(Kind, seq, BuildId, StatementId, ThreadId, MonotonicTimestamp, ExecutionNode, Variables, LocalCount, WatchLocalIndexes, LimitMilliseconds, EndCause, WaitedMilliseconds, CaptureTicks, LocalsNotRecorded);

    /// <summary>Only on a hit: <see cref="TraceHitRecord.LocalsNotRecorded"/>.</summary>
    public bool LocalsNotRecorded { get; }

    /// <summary>Only on a hit: <see cref="TraceHitRecord.CaptureTicks"/>.</summary>
    public long CaptureTicks { get; }

    public TraceEventKind Kind { get; }

    /// <summary>Number of the trace event (the order of occurrence within the process, from 1). 0 before it is appended.</summary>
    public ulong Seq { get; }

    public Guid BuildId { get; }

    public int StatementId { get; }

    public int ThreadId { get; }

    /// <summary>Monotonic clock value of the trace event (Stopwatch.GetTimestamp).</summary>
    public long MonotonicTimestamp { get; }

    /// <summary>The Execution Node that was executing on that thread at that time (the iteration node if inside a loop). No node is null or the root.</summary>
    public ExecutionNode? ExecutionNode { get; }

    /// <summary>Values of the hit (evaluation results of Watch Expressions after the Locals). Empty if not a hit.</summary>
    public IReadOnlyList<TraceValueNode> Variables { get; }

    /// <summary>Only on a hit: the number of Locals, from the start of <see cref="Variables"/> (<see cref="TraceHitRecord.LocalCount"/>).</summary>
    public int LocalCount { get; }

    /// <summary>Only on a hit: <see cref="TraceHitRecord.WatchLocalIndexes"/>.</summary>
    public int[]? WatchLocalIndexes { get; }

    /// <summary>On wait starts and ends: the limit of the wait (ms). Indefinite is <see cref="System.Threading.Timeout.Infinite"/>.</summary>
    public int LimitMilliseconds { get; }

    /// <summary>Only on a wait end: the reason for leaving.</summary>
    public WaitEndCause EndCause { get; }

    /// <summary>Only on a wait end: the ms actually waited.</summary>
    public int WaitedMilliseconds { get; }
}
