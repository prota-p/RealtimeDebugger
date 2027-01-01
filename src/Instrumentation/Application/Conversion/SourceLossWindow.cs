using System;
using System.Collections.Generic;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Window of the Source Loss (observed facts discarded before emit) reported at a tick boundary. Input contract of <see cref="ObservationTickMessageConverter"/>.</summary>
/// <remarks>
/// The window is "from the tick after the previous emit to the current tick" (both ends included). While disconnected, Emit itself does not run, so the window widens naturally.
/// The buffer side does not know ticks, so composing the window is the responsibility of the emitter that drains it, and it is passed to Conversion in this type.
/// </remarks>
internal readonly struct SourceLossWindow
{
    public SourceLossWindow(
        IReadOnlyDictionary<Guid, DroppedTraceEvents> droppedTraceEventsByProject,
        IReadOnlyDictionary<Guid, long> internalLossesByProject,
        ulong fromTickSeq,
        ulong toTickSeq)
    {
        DroppedTraceEventsByProject = droppedTraceEventsByProject;
        InternalLossesByProject = internalLossesByProject;
        FromTickSeq = fromTickSeq;
        ToTickSeq = toTickSeq;
    }

    /// <summary>key = BuildId. Observations discarded or truncated because of an internal inconsistency of RTD itself (an inconsistency between the rewriter and the Map). Counted coarsely regardless of kind.</summary>
    public IReadOnlyDictionary<Guid, long> InternalLossesByProject { get; }

    /// <summary>key = BuildId. Trace events over the limit. Attribution is per Project because the loss records on the debugger side are split into a file per Project.</summary>
    public IReadOnlyDictionary<Guid, DroppedTraceEvents> DroppedTraceEventsByProject { get; }

    public bool HasDrops => DroppedTraceEventsByProject.Count > 0 || InternalLossesByProject.Count > 0;

    public ulong FromTickSeq { get; }

    public ulong ToTickSeq { get; }
}
