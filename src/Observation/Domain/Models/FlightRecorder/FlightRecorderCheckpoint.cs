using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Checkpoint that speeds up seeking. The accumulation of both layers as of tick C (Layer 1 = last hit per statement, Layer 2 = Latest Recorded Value per statement, held, last wait, current set).</summary>
/// <remarks>
/// Derived data of ProjectFlightRecorder (not included in the recording format). Placed at a fixed interval, and discarded following the window.
/// Building a snapshot is then only "copy the latest checkpoint at or before T, and fold the diffs / records of (C, T] forward".
/// For Layer 2 the recorder holds the current value (<see cref="ProjectTraceState"/>), so placing one only copies it and needs no forward folding.
/// The arrays are not rewritten after construction (they are copied to become the base of the next checkpoint or snapshot).
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class FlightRecorderCheckpoint
{
    public ulong TickSeq { get; }

    public ulong[] LastHitByStatement { get; }

    /// <summary>Derived state of Layer 2 as of tick C (Latest Recorded Values and held; also the range that could not be folded, if any). A snapshot copies this and moves forward.</summary>
    public ProjectTraceState TraceState { get; }

    public FlightRecorderCheckpoint(
        ulong tickSeq,
        ulong[] lastHitByStatement,
        ProjectTraceState traceState)
    {
        TickSeq = tickSeq;
        LastHitByStatement = lastHitByStatement;
        TraceState = traceState;
    }

    /// <summary>Estimated number of bytes of memory this checkpoint occupies (the two per-statement arrays + header; held and last waits are shared references and are not counted).</summary>
    public long EstimatedBytes => LastHitByStatement.Length * (sizeof(ulong) + 8L) + 64;
}
