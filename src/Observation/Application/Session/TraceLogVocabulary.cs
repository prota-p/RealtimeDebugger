using System.Text.Json.Serialization;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Kind of a row of trace-log (the `type` field). Only hit rows have no `type`.</summary>
[Governance.ExternalShape]
internal enum TraceLogLineType
{
    /// <summary>First row of a chunk or extract (what it belongs to, and its range).</summary>
    Meta,

    /// <summary>Boundary up to which old chunks were deleted because the retained count was exceeded.</summary>
    Rotated,

    /// <summary>One window of loss.</summary>
    Lost,

    /// <summary>A thread started waiting at the gate of a WaitPoint (the same for limited and unlimited waits).</summary>
    WaitStart,

    /// <summary>A thread left the gate of a WaitPoint.</summary>
    WaitEnd,

    /// <summary>The held list (only when it changed in the tick; the whole list).</summary>
    Held,

    /// <summary>The current set was switched (the first tick processed after the switch).</summary>
    CurrentSet,

    /// <summary>Execution Node (one call of a method that has a Tracepoint). Only in the node files directly under the run.</summary>
    Node,

    /// <summary>In a Recording extract, real time of a tick without execution (no tick row in the timeline). The time of a trace event is its own and cannot be used as the time of the tick.</summary>
    Tick,
}

/// <summary>Where the lost observations were discarded. An AI separates losses on the debuggee side and the debugger side with one grep on origin.</summary>
[Governance.ExternalShape]
internal enum LostOrigin
{
    /// <summary>Discarded on the debuggee side before emit (overflow of the send buffer).</summary>
    Source,

    /// <summary>Discarded in the tick processing of the debugger (unreadable records, unknown kinds, exceptions in processing).</summary>
    Debugger,

    /// <summary>Discarded on the write path of the debugger side (bounded queue overflow, append failure, a failure of the writer or of the tick callback). Size never discards a row: it only starts a new chunk.</summary>
    Writer,
}

/// <summary>`reason` of a lost row. The values used differ per origin.</summary>
[Governance.ExternalShape]
internal enum LostReason
{
    /// <summary>source: the send buffer of trace events overflowed, or they were dropped by the limit of one message.</summary>
    EventBuffer,

    /// <summary>source: the debuggee discarded or truncated it because of an internal inconsistency of RTD itself (details in the debuggee's log).</summary>
    Internal,

    /// <summary>debugger: a trace event of unknown kind (hit, wait start, wait end).</summary>
    UnknownTraceEventKind,

    /// <summary>debugger: executed bits beyond the statement count of the Map.</summary>
    OversizedExecutedBits,

    /// <summary>debugger: an exception during tick processing discarded the rest of the tick.</summary>
    ProcessingFailed,

    /// <summary>debugger: the Execution Node table of the run exceeded its limit, and the nodes that arrived least recently were discarded (hits remain; parents of hits that point to those nodes cannot be followed).</summary>
    ExecutionNodeLimit,

    /// <summary>writer: the processing that receives ticks failed with an exception.</summary>
    TickCallbackFailed,

    /// <summary>writer: the bounded queue waiting to be written overflowed.</summary>
    QueueOverflow,

    /// <summary>writer: the write processing failed with an exception.</summary>
    WriterFailed,

    /// <summary>writer: appending to the file failed.</summary>
    AppendFailed,

    /// <summary>A kind or reason the writer or reader does not know (version mismatch). Only the count is kept. The string is `unknown`.</summary>
    [JsonStringEnumMemberName("unknown")]
    Unspecified,
}

/// <summary>`kind` of a lost row (what was discarded). debugger rows and the rows of node files have it.</summary>
[Governance.ExternalShape]
internal enum LostKind
{
    /// <summary>Trace events (hits, wait starts, and wait ends).</summary>
    TraceEvent,

    /// <summary>Execution Activity (executed bits).</summary>
    ExecutionActivity,

    /// <summary>Execution Nodes (hits remain; the parent rows of hits and nodes in the window may be missing).</summary>
    ExecutionNode,

    /// <summary>A kind the debugger or reader does not know (version mismatch). The string is `unknown`.</summary>
    [JsonStringEnumMemberName("unknown")]
    Unspecified,
}
