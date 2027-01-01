using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>Where an observed fact was discarded. A loss carried in a tick is either on the debuggee side (source) or in the debugger's tick processing (debugger).</summary>
/// <remarks>A loss in the debugger's write-out path (writer) happens after the tick, so it does not appear here and is written only in trace-log.</remarks>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum ObservationLossOrigin
{
    /// <summary>Discarded by the debuggee before sending (Source Loss).</summary>
    Source,

    /// <summary>Discarded by the debugger's tick processing after receiving.</summary>
    Debugger,
}

/// <summary>Kind of the discarded observed facts.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum ObservationLossKind
{
    /// <summary>A kind the debugger cannot interpret (version mismatch). A catch-all so that at least the count is not lost.</summary>
    Unspecified,

    /// <summary>Trace events (`Trace Event`: hits and the starts and ends of waits). Whether a thread is held is carried separately by the list, so held is not wrong even if wait rows are dropped.</summary>
    TraceEvent,

    /// <summary>Layer 1 Execution Activity (the executed bits of the tick).</summary>
    ExecutionActivity,

    /// <summary>Observations the debuggee discarded or truncated because of RTD's own internal inconsistency (such as between the rewriter and the Map). Rare, so counted roughly regardless of kind (details are in the debuggee's log).</summary>
    Internal,

    /// <summary>Execution Nodes (discarded from the run's table or from the node file). The hits remain (counted separately). Parents of hits and nodes in the window may not be traceable.</summary>
    ExecutionNode,
}

/// <summary>Reason for discarding. For source, the debuggee counted and reported it per kind, and the kind expresses the reason.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum ObservationLossReason
{
    /// <summary>Counted and reported by the debuggee (overflow of the send buffer, the limit of one message).</summary>
    SourceReported,

    /// <summary>A trace event of an unknown kind (not a hit, wait start, or wait end) (version mismatch or a broken peer).</summary>
    UnknownTraceEventKind,

    /// <summary>Executed bits beyond the number of statements in the Map (version mismatch or a broken peer). The excess cannot be assigned to statements.</summary>
    OversizedExecutedBits,

    /// <summary>An exception during tick processing.</summary>
    ProcessingFailed,

    /// <summary>The run's table of Execution Nodes exceeded its limit. Nodes are discarded starting from the one whose last arrival is oldest.</summary>
    ExecutionNodeLimit,
}

/// <summary>Observation Loss of one Project (where it was discarded, kind, reason, window, count). The window is a TickSeq range with both ends inclusive.</summary>
/// <remarks>
/// For source, carries as is the window the debuggee closed at each emit boundary. For debugger, makes a window of the one discarded tick.
/// Both reach the Flight Recorder, trace-log, the Control API, Recordings, and the UI in the same sequence (the appearance does not change by path).
/// </remarks>
/// <param name="BuildId">Build of the lost observations.</param>
/// <param name="Origin">Where they were discarded (the debuggee side or the debugger's tick processing).</param>
/// <param name="Kind">Kind of the discarded observations.</param>
/// <param name="Reason">Reason for discarding.</param>
/// <param name="FromTickSeq">First tick of the window (both ends inclusive). "Absent" in a tick that overlaps the window is read as "unknown".</param>
/// <param name="ToTickSeq">Last tick of the window.</param>
/// <param name="Count">Number discarded.</param>
/// <param name="FirstSeq">Only for source losses of trace events: number of the first discarded trace event of this project. Discards are one contiguous stretch at the end of the tick, so later-numbered trace events of this project are not in that tick.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public readonly record struct ObservationLossEntry(
    Guid BuildId,
    ObservationLossOrigin Origin,
    ObservationLossKind Kind,
    ObservationLossReason Reason,
    ulong FromTickSeq,
    ulong ToTickSeq,
    long Count,
    ulong? FirstSeq = null)
{
    /// <summary>Source Loss reported by the debuggee.</summary>
    public static ObservationLossEntry FromSource(Guid buildId, ObservationLossKind kind, ulong fromTickSeq, ulong toTickSeq, long count, ulong? firstSeq = null)
        => new(buildId, ObservationLossOrigin.Source, kind, ObservationLossReason.SourceReported, fromTickSeq, toTickSeq, count, firstSeq);

    /// <summary>The debugger's tick processing discarded one tick's worth.</summary>
    [Governance.MarkSink]
    public static ObservationLossEntry FromDebugger(Guid buildId, ObservationLossKind kind, ObservationLossReason reason, ulong tickSeq, long count)
        => new(buildId, ObservationLossOrigin.Debugger, kind, reason, tickSeq, tickSeq, count);
}
