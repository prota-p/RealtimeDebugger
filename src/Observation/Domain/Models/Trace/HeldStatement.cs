using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>A statement at which threads are held at the WaitPoint gate. Does not distinguish finite from infinite. Built from the held list the debuggee sends every tick (not by adding and subtracting trace events).</summary>
/// <remarks>
/// Disappears when all threads have left.
/// </remarks>
/// <param name="StatementId">The held statement.</param>
/// <param name="Threads">The held threads (in ascending order of thread number).</param>
/// <param name="Since">Real time at which the earliest held thread at that statement was held.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record HeldStatement(int StatementId, IReadOnlyList<HeldThread> Threads, DateTimeOffset Since);

/// <summary>One thread held at a WaitPoint.</summary>
/// <param name="ThreadId">The held thread.</param>
/// <param name="ExecutionNodeId">Number of the Execution Node running on that thread when it was held (the same as in the wait start trace event). 0 means no node.</param>
/// <param name="Since">Real time at which it was held (the debuggee's clock).</param>
/// <param name="LimitMs">Limit of the wait (milliseconds). null means infinite.</param>
/// <param name="StartSeq">Number of the wait start trace event.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public readonly record struct HeldThread(int ThreadId, long ExecutionNodeId, DateTimeOffset Since, int? LimitMs, ulong StartSeq);
