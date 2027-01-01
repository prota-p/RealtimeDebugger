using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;
using StoppedThread = RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints.StoppedThread;

namespace RealtimeDebugger.Instrumentation.Application.ObservationTick;

/// <summary>Decides the Execution Nodes to carry in a tick from the trace events to send (hits and waits) and the held threads. Nodes are also numbered here (used only by the sending thread; no synchronization needed).</summary>
/// <remarks>
/// Follows the parents from the node of a trace event and carries only the nodes not yet sent in the current period, in the order where parents come first. It can stop at a marked node
/// because "the ancestors of a marked node are marked" (a node is always carried together with its ancestors). A node with neither trace events nor descendants with trace events is never followed, so it is not sent.
/// When the period changes, all marks become invalid, and the next node a trace event points to is carried again, with its ancestors, under the same numbers (the receiver recovers the nodes of an undelivered tick in the next period).
/// A node once carried is never removed (only trace events are removed by the size limit), so a number never changes once assigned.
/// </remarks>
internal sealed class ExecutionNodeSender
{
    private readonly ulong _resendIntervalTicks;

    private readonly List<ExecutionNode> _path = new List<ExecutionNode>();

    private long _lastNodeId;

    // If the SentStamp of a node is this value, it has been sent in the current period (the initial value of a node is 0)
    private long _stamp = 1;
    private ulong _period = ulong.MaxValue;

    public ExecutionNodeSender(ulong resendIntervalTicks = RealtimeDebugger.Protocol.Messages.ExecutionNode.ResendIntervalTicks)
    {
        if (resendIntervalTicks == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(resendIntervalTicks), "The resend interval must be at least one tick.");
        }

        _resendIntervalTicks = resendIntervalTicks;
    }

    public void ForgetSent() => _stamp++;

    /// <summary>Writes node numbers on the trace events and held threads of <paramref name="message"/> (in the same order as the records in the arguments) and carries the nodes needed.</summary>
    /// <remarks>Trace events are followed in the order of their numbers, then the held threads, so node numbers follow "the order in which the first trace event pointing to each node occurred".</remarks>
    public void AppendNodesOf(
        ulong tickSeq,
        IReadOnlyList<TraceEventRecord> traceEvents,
        IReadOnlyList<StoppedThread> stoppedThreads,
        ObservationTickMessage message)
    {
        if (traceEvents.Count == 0 && stoppedThreads.Count == 0)
        {
            return;
        }

        var period = tickSeq / _resendIntervalTicks;
        if (period != _period)
        {
            _period = period;
            _stamp++;
        }

        for (var i = 0; i < traceEvents.Count; i++)
        {
            var id = AppendAndGetId(traceEvents[i].ExecutionNode, message);
            if (id != 0)
            {
                message.TraceEvents[i].ExecutionNodeId = id;
            }
        }

        // A held thread produces no trace events, so its node is resent from the list (the receiver can look up the node even while the thread is held)
        for (var i = 0; i < stoppedThreads.Count; i++)
        {
            var id = AppendAndGetId(stoppedThreads[i].ExecutionNode, message);
            if (id != 0)
            {
                message.StoppedThreads[i].ExecutionNodeId = id;
            }
        }
    }

    private long AppendAndGetId(ExecutionNode? node, ObservationTickMessage message)
    {
        if (node == null || ReferenceEquals(node, ExecutionNode.Root))
        {
            return 0;
        }

        AppendWithUnsentAncestors(node, message);
        return node.Id;
    }

    private void AppendWithUnsentAncestors(ExecutionNode node, ObservationTickMessage message)
    {
        var stamp = _stamp;
        if (node.SentStamp == stamp)
        {
            return;
        }

        var path = _path;
        for (var unsent = node; !ReferenceEquals(unsent, ExecutionNode.Root) && unsent.SentStamp != stamp; unsent = unsent.Parent)
        {
            path.Add(unsent);
        }

        for (var i = path.Count - 1; i >= 0; i--)
        {
            var unsent = path[i];
            if (unsent.Id == 0)
            {
                unsent.Id = ++_lastNodeId;
            }

            unsent.SentStamp = stamp;
            message.ExecutionNodes.Add(ObservationTickMessageConverter.ConvertExecutionNode(unsent));
        }

        path.Clear();
    }
}
