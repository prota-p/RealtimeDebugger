using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Threading;
using ExecutionNode = RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes.ExecutionNode;
using ExecutionNodeMessage = RealtimeDebugger.Protocol.Messages.ExecutionNode;
using StoppedThread = RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints.StoppedThread;
using StoppedThreadMessage = RealtimeDebugger.Protocol.Messages.StoppedThread;
using TraceEventKind = RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents.TraceEventKind;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the runtime observation collected at a tick boundary to the Protocol ObservationTickMessage.</summary>
/// <remarks>The caller passes timestamp / timeAnchor (Conversion does not refer to environment state). The variable tree of a hit is delegated to <see cref="TraceValueNodeMessageConverter"/>.</remarks>
internal static class ObservationTickMessageConverter
{
    public static ObservationTickMessage Convert(
        ulong tickSeq,
        DateTimeOffset timestamp,
        MonotonicTimeAnchor timeAnchor,
        IReadOnlyList<ProjectExecutionActivitySnapshot> executionActivitySnapshots,
        IReadOnlyList<TraceEventRecord> traceEvents,
        IReadOnlyList<StoppedThread> stoppedThreads,
        SourceLossWindow sourceLossWindow)
    {
        var message = new ObservationTickMessage
        {
            TickSeq = tickSeq,
            TimestampUnixMs = timestamp.ToUnixTimeMilliseconds()
        };

        message.ExecutionActivitySnapshots.AddRange(executionActivitySnapshots);

        for (var i = 0; i < traceEvents.Count; i++)
        {
            message.TraceEvents.Add(ConvertTraceEvent(traceEvents[i], timeAnchor));
        }

        for (var i = 0; i < stoppedThreads.Count; i++)
        {
            message.StoppedThreads.Add(ConvertStoppedThread(stoppedThreads[i], timeAnchor));
        }

        foreach (var pair in sourceLossWindow.DroppedTraceEventsByProject)
        {
            message.SourceLosses.Add(new SourceLoss
            {
                BuildIdGuid = pair.Key,
                Kind = SourceLossKind.TraceEvent,
                FromTickSeq = sourceLossWindow.FromTickSeq,
                ToTickSeq = sourceLossWindow.ToTickSeq,
                Count = pair.Value.Count,
                FirstSeq = pair.Value.FirstSeq,
            });
        }

        foreach (var pair in sourceLossWindow.InternalLossesByProject)
        {
            message.SourceLosses.Add(new SourceLoss
            {
                BuildIdGuid = pair.Key,
                Kind = SourceLossKind.Internal,
                FromTickSeq = sourceLossWindow.FromTickSeq,
                ToTickSeq = sourceLossWindow.ToTickSeq,
                Count = pair.Value,
            });
        }

        return message;
    }

    /// <summary>Converts a numbered node to the form carried in a tick. No parent (the root) is 0.</summary>
    public static ExecutionNodeMessage ConvertExecutionNode(ExecutionNode node)
        => new ExecutionNodeMessage
        {
            BuildIdGuid = node.Project.BuildId,
            NodeId = node.Id,
            ParentNodeId = node.Parent.Id,
            EntryStatementId = node.EntryStatementId,
            ThreadId = node.ThreadId,
            Iteration = node.Iteration,
        };

    public static ProjectExecutionActivitySnapshot ConvertProjectExecutionActivitySnapshot(Guid buildId, int[] executedBits)
    {
        var snapshot = new ProjectExecutionActivitySnapshot
        {
            BuildIdGuid = buildId
        };
        snapshot.ExecutedBits.AddRange(executedBits);

        return snapshot;
    }

    private static TraceEvent ConvertTraceEvent(in TraceEventRecord record, in MonotonicTimeAnchor timeAnchor)
    {
        var message = new TraceEvent
        {
            Seq = record.Seq,
            BuildIdGuid = record.BuildId,
            StatementId = record.StatementId,
            ThreadId = record.ThreadId,
            TimestampUnixMicros = timeAnchor.ToUnixTimeMicros(record.MonotonicTimestamp),
        };

        switch (record.Kind)
        {
            case TraceEventKind.Hit:
                var hit = new TraceHitBody { LocalsNotRecorded = record.LocalsNotRecorded };
                // The list it goes into tells the origin: Locals go to locals, evaluation results of expressions go to watch_expressions.
                var values = record.Variables;
                var localIndexes = record.WatchLocalIndexes;
                for (var i = 0; i < record.LocalCount; i++)
                {
                    hit.Locals.Add(TraceValueNodeMessageConverter.ConvertVariableNode(values[i]));
                }

                for (var i = record.LocalCount; i < values.Count; i++)
                {
                    // An expression that is a Locals variable itself points to it by number, without sending the value twice.
                    var localIndex = localIndexes?[i - record.LocalCount] ?? CompiledTraceValueExpression.NotALocal;
                    hit.WatchExpressions.Add(localIndex == CompiledTraceValueExpression.NotALocal
                        ? new WatchExpressionValue { Node = TraceValueNodeMessageConverter.ConvertVariableNode(values[i]) }
                        : new WatchExpressionValue { LocalIndex = localIndex });
                }

                message.Hit = hit;
                break;

            case TraceEventKind.WaitStart:
                var start = new WaitStartBody();
                if (record.LimitMilliseconds != Timeout.Infinite)
                {
                    start.LimitMs = record.LimitMilliseconds;
                }

                message.WaitStart = start;
                break;

            case TraceEventKind.WaitEnd:
                var end = new WaitEndBody
                {
                    Reason = ConvertEndCause(record.EndCause),
                    WaitedMs = record.WaitedMilliseconds,
                };
                if (record.LimitMilliseconds != Timeout.Infinite)
                {
                    end.LimitMs = record.LimitMilliseconds;
                }

                message.WaitEnd = end;
                break;
        }

        return message;
    }

    private static StoppedThreadMessage ConvertStoppedThread(in StoppedThread stoppedThread, in MonotonicTimeAnchor timeAnchor)
    {
        var message = new StoppedThreadMessage
        {
            BuildIdGuid = stoppedThread.BuildId,
            StatementId = stoppedThread.StatementId,
            ThreadId = stoppedThread.ThreadId,
            SinceUnixMicros = timeAnchor.ToUnixTimeMicros(stoppedThread.MonotonicSince),
            StartSeq = stoppedThread.StartSeq,
        };

        if (stoppedThread.LimitMilliseconds != Timeout.Infinite)
        {
            message.LimitMs = stoppedThread.LimitMilliseconds;
        }

        return message;
    }

    private static WaitEndReason ConvertEndCause(WaitEndCause cause)
        => cause switch
        {
            WaitEndCause.Elapsed => WaitEndReason.Elapsed,
            WaitEndCause.Resume => WaitEndReason.Resume,
            WaitEndCause.Shutdown => WaitEndReason.Shutdown,
            WaitEndCause.Disconnect => WaitEndReason.Disconnect,
            _ => WaitEndReason.Unspecified,
        };
}
