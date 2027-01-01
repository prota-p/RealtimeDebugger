using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>The fact that the statement last finished waiting at the WaitPoint gate (the current value of wait end trace events folded per statement). Does not distinguish finite from infinite.</summary>
/// <remarks>
/// The counterpart of <see cref="HeldStatement"/>. held disappears when the thread leaves, but this is a record of "last waited", so it remains like the last hit.
/// If the same tick has multiple ends for the same statement, the last by number.
/// </remarks>
/// <param name="StatementId">The statement that waited.</param>
/// <param name="TickSeq">Tick in which it last finished waiting.</param>
/// <param name="ThreadId">The thread that waited.</param>
/// <param name="WaitMs">Time waited (milliseconds).</param>
/// <param name="At">Real time at which the wait finished.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record WaitedStatement(int StatementId, ulong TickSeq, int ThreadId, int WaitMs, DateTimeOffset At);
