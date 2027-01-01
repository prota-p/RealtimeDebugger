using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>One trace event (`Trace Event`). The common form that carries hits and the starts and ends of waits in one sequence.</summary>
/// <remarks>
/// The sequence is in number order. The number is a sequential number within the run that the debuggee assigns when it queues the trace event; even across projects, sorting by number gives the order in which they happened.
/// A missing number is a dropped trace event (<see cref="ObservationLossEntry"/> conveys the loss). In the External Shape, the kind is expressed by <c>kind</c> (hit / waitStart / waitEnd).
/// </remarks>
/// <param name="BuildId">Build of the trace event.</param>
/// <param name="StatementId">Statement of the trace event.</param>
/// <param name="ThreadId">Thread of the trace event.</param>
/// <param name="At">Real time of the trace event (the clock of the debuggee's machine; finer than a tick).</param>
/// <param name="ExecutionNodeId">Number of the Execution Node running on that thread at that time (unique within the run). 0 means no node.</param>
/// <param name="Seq">Number of the trace event (the order in which they happened within the run; from 1).</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public abstract record TraceEventEntry(Guid BuildId, int StatementId, int ThreadId, DateTimeOffset At, long ExecutionNodeId, ulong Seq);

/// <summary>The trace event of passing a statement with a Tracepoint once (`TraceHit`).</summary>
/// <param name="BuildId">Build of the hit.</param>
/// <param name="StatementId">The statement passed.</param>
/// <param name="ThreadId">The thread that passed.</param>
/// <param name="At">Real time of the pass.</param>
/// <param name="Locals">Locals of the statement at that time (the variables visible at that statement). Empty for a hit that passed under a setting that does not take Locals (<see cref="LocalsNotRecorded"/>).</param>
/// <param name="ExecutionNodeId">Number of the Execution Node running on that thread at the time of the pass. 0 means no node.</param>
/// <param name="Seq">Number of the trace event.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record TraceHitEntry(
    Guid BuildId,
    int StatementId,
    int ThreadId,
    DateTimeOffset At,
    IReadOnlyList<VariableNode> Locals,
    long ExecutionNodeId = 0,
    ulong Seq = 0) : TraceEventEntry(BuildId, StatementId, ThreadId, At, ExecutionNodeId, Seq)
{
    /// <summary>Evaluation results of the Watch Expressions at that time (in the order placed; the name is the expression). Empty for a statement that had no expressions placed.</summary>
    /// <remarks>
    /// The source (Locals, or an expression a person wrote) is determined by which of the two lists it is in. The instrumentation at the time of the pass separates them, and changing the intent later does not change this.
    /// If an expression is a Locals variable itself (<c>result</c>), its element points to the instance of the same value in <see cref="Locals"/> (no copy is held). In the External Shape, the value is written in both lists.
    /// </remarks>
    public IReadOnlyList<VariableNode> WatchExpressions { get; init; } = [];

    /// <summary>Whether the hit passed under a setting that does not take Locals. If true, <see cref="Locals"/> is empty and only the values of expressions remain (variable values cannot be seen later).</summary>
    /// <remarks>Determined by the setting at the time of the pass, and does not change even if the setting is restored later. A mark to tell this from the empty Locals of a statement without variables. In the External Shape, written only when true.</remarks>
    public bool LocalsNotRecorded { get; init; }
}

/// <summary>The trace event of a thread starting to wait at the WaitPoint gate. The same form for finite and infinite.</summary>
/// <param name="BuildId">The build that waited.</param>
/// <param name="StatementId">Statement of the WaitPoint.</param>
/// <param name="ThreadId">The thread that started waiting.</param>
/// <param name="At">Real time at which the wait started.</param>
/// <param name="LimitMs">Limit of the wait (milliseconds). null means infinite.</param>
/// <param name="ExecutionNodeId">Number of the Execution Node running on that thread when the wait started. 0 means no node. The end trace event has the same number.</param>
/// <param name="Seq">Number of the trace event.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record WaitStartEntry(
    Guid BuildId,
    int StatementId,
    int ThreadId,
    DateTimeOffset At,
    int? LimitMs,
    long ExecutionNodeId = 0,
    ulong Seq = 0) : TraceEventEntry(BuildId, StatementId, ThreadId, At, ExecutionNodeId, Seq);

/// <summary>The trace event of a thread leaving the WaitPoint gate.</summary>
/// <param name="BuildId">The build that waited.</param>
/// <param name="StatementId">Statement of the WaitPoint.</param>
/// <param name="ThreadId">The thread that left.</param>
/// <param name="At">Real time at which it left.</param>
/// <param name="Reason">Reason it left.</param>
/// <param name="WaitedMs">Time actually waited (milliseconds; not the configured value).</param>
/// <param name="LimitMs">Limit of the wait that ended (milliseconds). null means infinite. The same value as in the start trace event (<see cref="WaitStartEntry.LimitMs"/>).</param>
/// <param name="ExecutionNodeId">Number of the Execution Node running on that thread when the wait started. 0 means no node.</param>
/// <param name="Seq">Number of the trace event.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record WaitEndEntry(
    Guid BuildId,
    int StatementId,
    int ThreadId,
    DateTimeOffset At,
    WaitEndReason Reason,
    int WaitedMs,
    int? LimitMs,
    long ExecutionNodeId = 0,
    ulong Seq = 0) : TraceEventEntry(BuildId, StatementId, ThreadId, At, ExecutionNodeId, Seq);

/// <summary>Reason a thread left the gate.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum WaitEndReason
{
    /// <summary>It left, but the reason cannot be determined (unset or unknown value on the wire). A catch-all so that a missing reason is not turned into a normal value.</summary>
    Unspecified,

    /// <summary>The time limit was reached.</summary>
    Elapsed,

    /// <summary>Released by a configuration change (change or removal of the entry = a Resume edit).</summary>
    Resume,

    /// <summary>Fail-open release by debuggee shutdown.</summary>
    Shutdown,

    /// <summary>Fail-open release by debugger disconnection (delivery is best-effort after reconnection).</summary>
    Disconnect,
}
