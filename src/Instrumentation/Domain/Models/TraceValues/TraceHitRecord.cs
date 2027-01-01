using System;
using System.Collections.Generic;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Record of one Tracepoint hit (statement, executing thread, hit time, variable values).</summary>
/// <remarks>The time is held as the monotonic clock value (Stopwatch timestamp), and conversion to wall clock happens at flush with <see cref="MonotonicTimeAnchor"/> (the wall clock is never read on the hot path).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceHitRecord
{
    /// <summary>A hit without evaluation results of expressions (all values are Locals).</summary>
    public TraceHitRecord(Guid buildId, int statementId, int threadId, long monotonicTimestamp, IReadOnlyList<TraceValueNode> variables)
        : this(buildId, statementId, threadId, monotonicTimestamp, variables, (variables ?? throw new ArgumentNullException(nameof(variables))).Count, watchLocalIndexes: null, executionNode: null)
    {
    }

    /// <param name="localCount">Number of Locals, from the start of <paramref name="variables"/>. The rest are the evaluation results of Watch Expressions.</param>
    /// <param name="watchLocalIndexes"><see cref="WatchLocalIndexes"/>.</param>
    /// <param name="captureTicks"><see cref="CaptureTicks"/>.</param>
    /// <param name="localsNotRecorded"><see cref="LocalsNotRecorded"/>.</param>
    public TraceHitRecord(Guid buildId, int statementId, int threadId, long monotonicTimestamp, IReadOnlyList<TraceValueNode> variables, int localCount, int[]? watchLocalIndexes = null, long captureTicks = 0, bool localsNotRecorded = false)
        : this(buildId, statementId, threadId, monotonicTimestamp, variables, localCount, watchLocalIndexes, executionNode: null, captureTicks, localsNotRecorded)
    {
    }

    private TraceHitRecord(Guid buildId, int statementId, int threadId, long monotonicTimestamp, IReadOnlyList<TraceValueNode> variables, int localCount, int[]? watchLocalIndexes, ExecutionNode? executionNode, long captureTicks = 0, bool localsNotRecorded = false)
    {
        if (localsNotRecorded && (localCount != 0 || watchLocalIndexes != null))
        {
            throw new ArgumentException("A hit that did not record its locals has neither locals nor local indexes.", nameof(localsNotRecorded));
        }

        LocalsNotRecorded = localsNotRecorded;
        CaptureTicks = captureTicks;
        BuildId = buildId;
        StatementId = statementId;
        ThreadId = threadId;
        MonotonicTimestamp = monotonicTimestamp;
        Variables = variables ?? throw new ArgumentNullException(nameof(variables));
        if ((uint)localCount > (uint)variables.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(localCount));
        }

        if (watchLocalIndexes != null && watchLocalIndexes.Length != variables.Count - localCount)
        {
            throw new ArgumentException("The local indexes must cover every Watch Expression result.", nameof(watchLocalIndexes));
        }

        LocalCount = localCount;
        WatchLocalIndexes = watchLocalIndexes;
        ExecutionNode = executionNode;
    }

    /// <summary>The Execution Node that was executing on that thread at the time of the hit. No node is null or the root.</summary>
    public ExecutionNode? ExecutionNode { get; }

    /// <summary>Returns a copy with the node set (the capture does not know the node, so the side that puts it in the send queue sets it).</summary>
    public TraceHitRecord WithExecutionNode(ExecutionNode? executionNode)
        => new TraceHitRecord(BuildId, StatementId, ThreadId, MonotonicTimestamp, Variables, LocalCount, WatchLocalIndexes, executionNode, CaptureTicks, LocalsNotRecorded);

    /// <summary>Whether the hit occurred under a configuration that does not record Locals. If true, <see cref="LocalCount"/> is 0 and <see cref="WatchLocalIndexes"/> is null.</summary>
    public bool LocalsNotRecorded { get; }

    /// <summary>Time taken to record the values (summaries of Locals and evaluation of Watch Expressions), in Stopwatch ticks. 0 if not measured.</summary>
    /// <remarks>Material for the usage (Observation Usage). The sending side sums it by statement and by thread and carries it in a tick; it is not sent per hit.</remarks>
    public long CaptureTicks { get; }

    public Guid BuildId { get; }

    public int StatementId { get; }

    public int ThreadId { get; }

    /// <summary>Monotonic clock value at the time of the hit (Stopwatch.GetTimestamp).</summary>
    public long MonotonicTimestamp { get; }

    /// <summary>Values of the hit. After the Locals (the first <see cref="LocalCount"/>) come the evaluation results of Watch Expressions, in the order they were placed.</summary>
    /// <remarks>The two are held in one array so that there is one allocation per hit. The single boundary number tells the origin.</remarks>
    public IReadOnlyList<TraceValueNode> Variables { get; }

    /// <summary>Number of Locals, from the start of <see cref="Variables"/>.</summary>
    public int LocalCount { get; }

    /// <summary>
    /// For each evaluation result of a Watch Expression, the number within Locals (when the expression is a Locals variable itself; otherwise
    /// <see cref="TraceValueExpressions.CompiledTraceValueExpression.NotALocal"/>). null if there is no such expression.
    /// </summary>
    /// <remarks>An element with a number is, in <see cref="Variables"/> too, the very value recorded in Locals (not recorded again). When sending, the number is sent, not the value. Points to the array held by the configuration of the statement (not allocated per hit).</remarks>
    public int[]? WatchLocalIndexes { get; }
}
