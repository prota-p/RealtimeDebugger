using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Immutable record that represents the set of statements hit during one tick (an element of the ring buffer).</summary>
/// <remarks>
/// Holds, as is, a copy of the hit set that the debuggee sends every tick (a bit sequence of 32-bit words; <see cref="Protocol.Messages.Encoding.StatementFlagBuffer"/> is the authority for the layout).
/// Because it is immutable once written, reading from the ring, folding, and Freeze are tick-exact.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed class ActivityDiff
{
    public ulong TickSeq { get; }

    /// <summary>Real time of this tick (the wall-clock attached by the debuggee). Used to align times across runs and machines.</summary>
    public DateTimeOffset TickAt { get; }

    /// <summary>Bit sequence of the statementIds hit (the same array of 32-bit words as on the wire). Must not be rewritten after construction.</summary>
    public IReadOnlyList<int> ExecutedBitWords { get; }

    public ActivityDiff(ulong tickSeq, DateTimeOffset tickAt, int[] executedBitWords)
    {
        TickSeq = tickSeq;
        TickAt = tickAt;
        ExecutedBitWords = executedBitWords;
    }
}
