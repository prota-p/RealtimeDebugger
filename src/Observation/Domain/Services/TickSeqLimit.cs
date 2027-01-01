using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Services;

/// <summary>Limit of the tick numbers accepted. The number is a value carried by the debuggee and Recordings, so an impossible size is not accepted as a fact.</summary>
/// <remarks>
/// Ticks advance by 1 from the start of the run (nominally 100 ms). The limit is 100 years' worth, which a legitimate run does not reach.
/// Having a limit cuts off, at the entrance, input that would make calculations using ticks (column counts, scale marks, range ends) wrap around at the end of <c>ulong</c>.
/// </remarks>
[DomainRole(DomainRole.DomainService)]
internal static class TickSeqLimit
{
    /// <summary>100 years' worth of ticks (100 ms × 10 × 60 × 60 × 24 × 365.25 × 100).</summary>
    public const ulong Max = 31_557_600_000;

    public static bool IsValid(ulong tickSeq) => tickSeq <= Max;
}
