using Google.Protobuf;
using RealtimeDebugger.Protocol.Transport;
using System;
using System.Collections.Generic;

namespace RealtimeDebugger.Protocol.Messages;

/// <summary>Fits an ObservationTickMessage within the receiver's limit for one message before it is sent.</summary>
/// <remarks>
/// The receiver closes the whole connection on a single message over the limit. What grows large is the trace events (the value trees of hits), so when over the limit, trace events are removed from the end and
/// the number removed is added to the Source Loss of the same tick (records the loss and continues observing). One tick is never split into multiple messages.
/// Execution Nodes and the held list are never removed (each item is small, and removing the list would make "held" wrong). A node that only removed trace events pointed to arrives as a node without trace events.
/// </remarks>
public static class ObservationTickSizeLimiter
{
    /// <summary>Size limit of one tick message. The receive limit minus a margin for the Envelope and the Source Loss rows.</summary>
    public const int MaxTickBytes = WebSocketMessageBroker.MaxMessageBytes - (64 * 1024);

    /// <summary>Measures the size of one tick message. A tick without trace events (the steady state) is not measured and gives null (only trace events grow large).</summary>
    public static int? Measure(ObservationTickMessage message)
        => message.TraceEvents.Count == 0 ? null : message.CalculateSize();

    /// <summary>Removes trace events from the end until the message fits within the limit.</summary>
    /// <param name="size">The size before removal, as returned by <see cref="Measure"/> (the size of message must not have changed since it was measured).</param>
    /// <returns>The number of trace events removed (0 if it already fits).</returns>
    public static int TrimTraceEvents(ObservationTickMessage message, int? size, int maxBytes, ulong fromTickSeq, ulong toTickSeq)
    {
        if (size is not { } measured || measured <= maxBytes)
        {
            return 0;
        }

        return TrimTraceEventsCore(message, measured, maxBytes, fromTickSeq, toTickSeq);
    }

    private static int TrimTraceEventsCore(ObservationTickMessage message, int size, int maxBytes, ulong fromTickSeq, ulong toTickSeq)
    {

        var tagSize = CodedOutputStream.ComputeTagSize(ObservationTickMessage.TraceEventsFieldNumber);

        // The number removed per project, and the smallest seq among those removed
        var droppedByProject = new Dictionary<Guid, (long Count, ulong FirstSeq)>();
        var keep = message.TraceEvents.Count;
        while (keep > 0 && size > maxBytes)
        {
            keep--;
            var traceEvent = message.TraceEvents[keep];
            var traceEventSize = traceEvent.CalculateSize();
            size -= tagSize + CodedOutputStream.ComputeLengthSize(traceEventSize) + traceEventSize;
            var buildId = traceEvent.BuildIdGuid;
            droppedByProject[buildId] = droppedByProject.TryGetValue(buildId, out var dropped)
                ? (dropped.Count + 1, Math.Min(dropped.FirstSeq, traceEvent.Seq))
                : (1, traceEvent.Seq);
        }

        var droppedCount = message.TraceEvents.Count - keep;
        for (var i = message.TraceEvents.Count - 1; i >= keep; i--)
        {
            message.TraceEvents.RemoveAt(i);
        }

        foreach (var pair in droppedByProject)
        {
            AddTraceEventLoss(message, pair.Key, pair.Value.Count, pair.Value.FirstSeq, fromTickSeq, toTickSeq);
        }

        return droppedCount;
    }

    private static void AddTraceEventLoss(ObservationTickMessage message, Guid buildId, long count, ulong firstSeq, ulong fromTickSeq, ulong toTickSeq)
    {
        // If a row for the same project already exists because of a buffer overflow, add to it (one row per project × kind). The seq is the smaller one (the overflow happened after the removed trace events).
        foreach (var sourceLoss in message.SourceLosses)
        {
            if (sourceLoss.Kind == SourceLossKind.TraceEvent && sourceLoss.BuildIdGuid == buildId)
            {
                sourceLoss.Count += count;
                sourceLoss.FirstSeq = sourceLoss.HasFirstSeq ? Math.Min(sourceLoss.FirstSeq, firstSeq) : firstSeq;
                return;
            }
        }

        message.SourceLosses.Add(new SourceLoss
        {
            BuildIdGuid = buildId,
            Kind = SourceLossKind.TraceEvent,
            FromTickSeq = fromTickSeq,
            ToTickSeq = toTickSeq,
            Count = count,
            FirstSeq = firstSeq,
        });
    }
}
