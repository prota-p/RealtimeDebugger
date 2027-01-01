using RealtimeDebugger.Observation.Domain.Models.Trace;
using ProtocolExecutionNode = RealtimeDebugger.Protocol.Messages.ExecutionNode;
using ProtocolStoppedThread = RealtimeDebugger.Protocol.Messages.StoppedThread;
using ProtocolTraceEvent = RealtimeDebugger.Protocol.Messages.TraceEvent;
using ProtocolWaitEndReason = RealtimeDebugger.Protocol.Messages.WaitEndReason;
using ProtocolWatchExpressionValue = RealtimeDebugger.Protocol.Messages.WatchExpressionValue;

namespace RealtimeDebugger.Observation.Application.Conversion;

internal static class TraceEventEntryConverter
{
    /// <summary>Returns true only when the kind (hit, start of a wait, end of a wait) is known. The caller counts a trace event without a body as a loss.</summary>
    /// <remarks>The caller checks the length of BuildId and the presence of the time first. A wait end without the waited time is a broken record (must not claim to be 0 ms) and gives false.</remarks>
    public static bool TryConvert(ProtocolTraceEvent traceEvent, out TraceEventEntry? entry)
    {
        var buildId = traceEvent.BuildIdGuid;
        var at = FromUnixMicros(traceEvent.TimestampUnixMicros);
        switch (traceEvent.BodyCase)
        {
            case ProtocolTraceEvent.BodyOneofCase.Hit:
                var locals = VariableNodeConverter.ConvertVariableNodes(traceEvent.Hit.Locals);
                if (!TryConvertWatchExpressions(traceEvent.Hit.WatchExpressions, locals, out var watchExpressions))
                {
                    entry = null;
                    return false;
                }

                entry = new TraceHitEntry(
                    buildId,
                    traceEvent.StatementId,
                    traceEvent.ThreadId,
                    at,
                    locals,
                    traceEvent.ExecutionNodeId,
                    traceEvent.Seq)
                {
                    WatchExpressions = watchExpressions,
                    LocalsNotRecorded = traceEvent.Hit.LocalsNotRecorded,
                };
                return true;

            case ProtocolTraceEvent.BodyOneofCase.WaitStart:
                entry = new WaitStartEntry(
                    buildId,
                    traceEvent.StatementId,
                    traceEvent.ThreadId,
                    at,
                    traceEvent.WaitStart.HasLimitMs ? traceEvent.WaitStart.LimitMs : null,
                    traceEvent.ExecutionNodeId,
                    traceEvent.Seq);
                return true;

            case ProtocolTraceEvent.BodyOneofCase.WaitEnd when traceEvent.WaitEnd.HasWaitedMs:
                entry = new WaitEndEntry(
                    buildId,
                    traceEvent.StatementId,
                    traceEvent.ThreadId,
                    at,
                    ConvertReason(traceEvent.WaitEnd.Reason),
                    traceEvent.WaitEnd.WaitedMs,
                    traceEvent.WaitEnd.HasLimitMs ? traceEvent.WaitEnd.LimitMs : null,
                    traceEvent.ExecutionNodeId,
                    traceEvent.Seq);
                return true;

            default:
                entry = null;
                return false;
        }
    }

    /// <summary>
    /// Builds the list of expression evaluation results. An element that arrived as a number (the expression is a variable of Locals itself) points to the same instance in <paramref name="locals"/> (the value is not duplicated).
    /// An element without content, or a number not in Locals, is a broken record and gives false.
    /// </summary>
    private static bool TryConvertWatchExpressions(
        IReadOnlyList<ProtocolWatchExpressionValue> values, IReadOnlyList<VariableNode> locals, out IReadOnlyList<VariableNode> watchExpressions)
    {
        watchExpressions = [];
        if (values.Count == 0)
        {
            return true;
        }

        var converted = new VariableNode[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            var value = values[i];
            switch (value.ValueCase)
            {
                case ProtocolWatchExpressionValue.ValueOneofCase.Node:
                    converted[i] = VariableNodeConverter.ConvertVariableNode(value.Node);
                    break;

                case ProtocolWatchExpressionValue.ValueOneofCase.LocalIndex when (uint)value.LocalIndex < (uint)locals.Count:
                    converted[i] = locals[value.LocalIndex];
                    break;

                default:
                    return false;
            }
        }

        watchExpressions = converted;
        return true;
    }

    /// <summary>Whether it has the body of a kind (oneof). A trace event without one means a version mismatch or a broken peer.</summary>
    public static bool HasKnownKind(ProtocolTraceEvent traceEvent)
        => traceEvent.BodyCase != ProtocolTraceEvent.BodyOneofCase.None;

    public static HeldThread Convert(ProtocolStoppedThread stoppedThread)
        => new(
            stoppedThread.ThreadId,
            stoppedThread.ExecutionNodeId,
            FromUnixMicros(stoppedThread.SinceUnixMicros),
            stoppedThread.HasLimitMs ? stoppedThread.LimitMs : null,
            stoppedThread.StartSeq);

    public static ExecutionNodeEntry Convert(ProtocolExecutionNode executionNode)
        => new(
            executionNode.BuildIdGuid,
            executionNode.NodeId,
            executionNode.ParentNodeId,
            executionNode.EntryStatementId,
            executionNode.ThreadId,
            executionNode.Iteration);

    private static DateTimeOffset FromUnixMicros(long unixMicros)
        => DateTimeOffset.UnixEpoch.AddTicks(unixMicros * 10);

    private static WaitEndReason ConvertReason(ProtocolWaitEndReason reason)
        => reason switch
        {
            ProtocolWaitEndReason.Elapsed => WaitEndReason.Elapsed,
            ProtocolWaitEndReason.Resume => WaitEndReason.Resume,
            ProtocolWaitEndReason.Shutdown => WaitEndReason.Shutdown,
            ProtocolWaitEndReason.Disconnect => WaitEndReason.Disconnect,
            // That it "left the wait" can be written as a fact, so leave only the reason as unknown (do not fall back to Resume)
            _ => WaitEndReason.Unspecified,
        };
}
