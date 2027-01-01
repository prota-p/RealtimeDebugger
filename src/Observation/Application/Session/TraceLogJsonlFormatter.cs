using System.Text.Json;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The single owner of the schema knowledge of the `trace-log/` chunks (JSONL).</summary>
/// <remarks>
/// Records: meta at the start of a chunk; one row = one trace event (hit, wait start waitStart, wait end waitEnd; all have the number `seq`);
/// held for a tick where the held list changed; currentSet for a tick where the current set was switched; lost, which makes discards and truncation visible (origin: source / debugger / writer).
/// Trace event rows also have the resolved position (file / line / method), like execution-activity, and one grep gives the complete meaning.
/// The rows also have the time (real time `at` per trace event). meta has no interpolation anchor: the same fact is never expressed in two ways, by rows and by meta.
/// When reading across projects, sort by `seq` (a sequence number within the run).
/// </remarks>
internal static class TraceLogJsonlFormatter
{
    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.Options;

    /// <summary>First row of a chunk (which run and build the rows are of). <see cref="Recording.RecordingJsonlFormatter"/> has the meta of extracts.</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Meta"/>).</param>
    /// <param name="Project">Key of the project. The field is absent for a project without a key.</param>
    /// <param name="RunId">Run of the rows. The identity of the Execution Facts is run × <paramref name="BuildId"/>.</param>
    /// <param name="BuildId">Build of the rows. Look up statementId in the Instrumentation Map of this build.</param>
    /// <param name="ProcessId">Process id of the debuggee. The field is absent for a run whose pid cannot be read (WebAssembly).</param>
    /// <param name="TickRange">Ticks of the period in which the chunk was written ([first, last]). lost rows of an earlier period may be in a later chunk.</param>
    /// <param name="StartedAt">Real time when the chunk was started.</param>
    /// <param name="CurrentSet">Current set when the chunk was started (rows up to a currentSet row in the chunk were recorded under this set). The field is absent while it has not been reported yet.</param>
    [Governance.ExternalShape]
    private sealed record ChunkMetaRecord(
        TraceLogLineType Type, string? Project, Guid RunId, Guid BuildId, int? ProcessId, IReadOnlyList<ulong> TickRange, DateTimeOffset StartedAt, ObservationSetRef? CurrentSet);

    /// <summary>hit row (one <see cref="TraceHitEntry"/>). Only this row has no `type`.</summary>
    /// <param name="Tick">Tick the hit belongs to.</param>
    /// <param name="Seq"><see cref="TraceEventEntry.Seq"/>.</param>
    /// <param name="At"><see cref="TraceHitEntry.At"/>.</param>
    /// <param name="StmtId"><see cref="TraceHitEntry.StatementId"/>.</param>
    /// <param name="File">File of the statement (relative path within the project, separated by `/`). Empty if it cannot be looked up in the Map.</param>
    /// <param name="Line">Start line of the statement.</param>
    /// <param name="Method">Method name of the statement. Empty if it cannot be looked up in the Map.</param>
    /// <param name="Thread"><see cref="TraceHitEntry.ThreadId"/>.</param>
    /// <param name="Node"><see cref="TraceHitEntry.ExecutionNodeId"/>. The field is absent for a hit outside any node. Look up nodes in the node files directly under the run (<see cref="ExecutionNodeJsonlFormatter"/>).</param>
    /// <param name="Locals"><see cref="TraceHitEntry.Locals"/>. An empty sequence for a hit under a configuration that does not record Locals (the field is always present).</param>
    /// <param name="WatchExpressions"><see cref="TraceHitEntry.WatchExpressions"/>. The field is absent if there are no evaluation results. A value whose expression specifies how to capture it has children (members and elements) accordingly.</param>
    /// <param name="LocalsNotRecorded"><see cref="TraceHitEntry.LocalsNotRecorded"/>. The field is absent for a hit that recorded Locals.</param>
    [Governance.ExternalShape]
    private sealed record HitRecord(
        ulong Tick, ulong Seq, DateTimeOffset At, int StmtId, string File, int Line, string Method, int Thread, long? Node, IReadOnlyList<ValueRecord> Locals, IReadOnlyList<ValueRecord>? WatchExpressions,
        bool? LocalsNotRecorded = null);

    /// <summary>One node of a value tree (<see cref="VariableNode"/>). Fields with default values are omitted.</summary>
    /// <param name="Name"><see cref="VariableNode.Name"/>.</param>
    /// <param name="Type"><see cref="VariableNode.TypeName"/>. The field is absent if unknown.</param>
    /// <param name="Kind"><see cref="VariableNode.Kind"/>. The field is absent if unknown.</param>
    /// <param name="Summary"><see cref="VariableNode.Summary"/>.</param>
    /// <param name="Status"><see cref="VariableNode.EvaluationStatus"/>. The field is absent if it could be evaluated (Ok).</param>
    /// <param name="NonPublic"><see cref="VariableNode.IsNonPublic"/>. The field is absent for a public member.</param>
    /// <param name="ChildCastType"><see cref="VariableNode.ChildCastTypeName"/>. The field is absent if empty.</param>
    /// <param name="NeedsCast"><see cref="VariableNode.NeedsCast"/>. The field is absent if false.</param>
    /// <param name="Children"><see cref="VariableNode.Children"/>. The field is absent if there are no children.</param>
    /// <param name="Sequence"><see cref="VariableNode.Sequence"/>. The field is absent if it is not a sequence.</param>
    /// <param name="OriginalLength"><see cref="VariableNode.OriginalLength"/>. The field is absent if it was not cut.</param>
    /// <param name="NodeLimited"><see cref="VariableNode.IsNodeLimited"/>. The field is absent if false.</param>
    [Governance.ExternalShape]
    private sealed record ValueRecord(
        string Name, string? Type, VariableKind? Kind, string Summary, EvaluationStatus? Status, bool? NonPublic, string? ChildCastType, bool? NeedsCast, IReadOnlyList<ValueRecord>? Children,
        SequenceRecord? Sequence = null, int? OriginalLength = null, bool? NodeLimited = null);

    /// <summary>State of a value seen as a sequence (<see cref="SequenceState"/>).</summary>
    /// <param name="Status"><see cref="SequenceState.Status"/>.</param>
    /// <param name="Count"><see cref="SequenceState.Count"/>. The field is absent if unknown.</param>
    /// <param name="More"><see cref="SequenceState.More"/>. The field is absent if false.</param>
    /// <param name="Detail"><see cref="SequenceState.Detail"/>. The field is absent if empty.</param>
    [Governance.ExternalShape]
    private sealed record SequenceRecord(SequenceStatus Status, long? Count, bool? More, string? Detail);


    /// <summary>lost row (one window of discarded observations). In ticks that overlap the window, read "no hit" as "unknown".</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Lost"/>).</param>
    /// <param name="Origin">Where it was discarded.</param>
    /// <param name="Reason">Reason for discarding (the values used differ per origin).</param>
    /// <param name="Kind">What was discarded. debugger rows and the rows of node files have it (for source, the reason represents the kind; writer rows of trace events mix the kinds).</param>
    /// <param name="FromTick">First tick of the window (both ends inclusive).</param>
    /// <param name="ToTick">Last tick of the window.</param>
    /// <param name="Count">Number discarded.</param>
    /// <param name="Tick">Tick the loss belongs to. Only rows of a Recording have it (windows of the continuous session output belong to no tick).</param>
    /// <param name="At">Real time of <paramref name="Tick"/>. Only rows of a Recording have it.</param>
    /// <param name="FirstSeq">Only source losses of trace events have it: number of the first trace event discarded in this project (later trace events of this project are not in the tick).</param>
    [Governance.ExternalShape]
    private sealed record LostRecord(TraceLogLineType Type, LostOrigin Origin, LostReason Reason, LostKind? Kind, ulong FromTick, ulong ToTick, long Count, ulong? Tick, DateTimeOffset? At, ulong? FirstSeq);

    /// <summary>Boundary up to which old chunks were deleted because the retained count was exceeded. The oldest remaining chunk has it.</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Rotated"/>).</param>
    /// <param name="ThroughTick">Chunks of the period up to this tick were deleted. The absence of rows before it does not mean "there was none".</param>
    [Governance.ExternalShape]
    private sealed record RotatedRecord(TraceLogLineType Type, ulong ThroughTick);

    /// <summary>Row for a wait start (one <see cref="WaitStartEntry"/>).</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.WaitStart"/>).</param>
    /// <param name="Tick">Tick the trace event belongs to.</param>
    /// <param name="Seq"><see cref="TraceEventEntry.Seq"/>.</param>
    /// <param name="At">Real time when the wait started.</param>
    /// <param name="StmtId">Statement of the WaitPoint.</param>
    /// <param name="File">File of the statement (relative path within the project, separated by `/`).</param>
    /// <param name="Line">Start line of the statement.</param>
    /// <param name="Method">Method name of the statement.</param>
    /// <param name="Thread">Thread that started waiting.</param>
    /// <param name="Node"><see cref="TraceEventEntry.ExecutionNodeId"/>. The field is absent for a wait outside any node. Look up nodes in the same node files as for hit rows.</param>
    /// <param name="LimitMs"><see cref="WaitStartEntry.LimitMs"/>. The field is absent for an unlimited wait.</param>
    [Governance.ExternalShape]
    private sealed record WaitStartRecord(
        TraceLogLineType Type, ulong Tick, ulong Seq, DateTimeOffset At, int StmtId, string File, int Line, string Method, int Thread, long? Node, int? LimitMs);

    /// <summary>Row for a wait end (one <see cref="WaitEndEntry"/>).</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.WaitEnd"/>).</param>
    /// <param name="Tick">Tick the trace event belongs to.</param>
    /// <param name="Seq"><see cref="TraceEventEntry.Seq"/>.</param>
    /// <param name="At">Real time when the thread left.</param>
    /// <param name="StmtId">Statement of the WaitPoint.</param>
    /// <param name="File">File of the statement (relative path within the project, separated by `/`).</param>
    /// <param name="Line">Start line of the statement.</param>
    /// <param name="Method">Method name of the statement.</param>
    /// <param name="Thread">Thread that left.</param>
    /// <param name="Node"><see cref="TraceEventEntry.ExecutionNodeId"/>. The field is absent for a wait outside any node.</param>
    /// <param name="Reason"><see cref="WaitEndEntry.Reason"/>.</param>
    /// <param name="WaitedMs"><see cref="WaitEndEntry.WaitedMs"/>.</param>
    /// <param name="LimitMs"><see cref="WaitEndEntry.LimitMs"/>. The field is absent for an unlimited wait.</param>
    [Governance.ExternalShape]
    private sealed record WaitEndRecord(
        TraceLogLineType Type, ulong Tick, ulong Seq, DateTimeOffset At, int StmtId, string File, int Line, string Method, int Thread, long? Node, WaitEndReason Reason, int WaitedMs, int? LimitMs);

    /// <summary>Row for the held list. The whole list at that time is written only for a tick where it changed (an empty list means "no thread is held").</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Held"/>).</param>
    /// <param name="Tick">Tick where the list changed.</param>
    /// <param name="At">Real time of <paramref name="Tick"/>.</param>
    /// <param name="Threads">Held threads (in statement order, and in thread order within the same statement).</param>
    [Governance.ExternalShape]
    private sealed record HeldRecord(TraceLogLineType Type, ulong Tick, DateTimeOffset At, IReadOnlyList<HeldThreadRecord> Threads);

    /// <summary>One held thread (<see cref="HeldThread"/>).</summary>
    /// <param name="StmtId">Statement where it is held.</param>
    /// <param name="Thread"><see cref="HeldThread.ThreadId"/>.</param>
    /// <param name="Node"><see cref="HeldThread.ExecutionNodeId"/>. The field is absent for a thread held outside any node.</param>
    /// <param name="Since"><see cref="HeldThread.Since"/>.</param>
    /// <param name="LimitMs"><see cref="HeldThread.LimitMs"/>. The field is absent for an unlimited wait.</param>
    /// <param name="StartSeq"><see cref="HeldThread.StartSeq"/>.</param>
    [Governance.ExternalShape]
    internal sealed record HeldThreadRecord(int StmtId, int Thread, long? Node, DateTimeOffset Since, int? LimitMs, ulong StartSeq);

    /// <summary>Row for a switch of the current set. Written for the first tick processed after the switch (hits of the tick may be under either the set before or after).</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.CurrentSet"/>).</param>
    /// <param name="Tick">Tick of the switch.</param>
    /// <param name="At">Real time of <paramref name="Tick"/>.</param>
    /// <param name="SetId">Id of the set switched to.</param>
    /// <param name="Name">Name of the set at that time.</param>
    [Governance.ExternalShape]
    private sealed record CurrentSetRecord(TraceLogLineType Type, ulong Tick, DateTimeOffset At, string SetId, string Name);

    /// <summary>Real time of a tick without execution (only in Recording extracts; not written for a tick that has a tick row in the timeline).</summary>
    /// <param name="Type">Kind of the row (<see cref="TraceLogLineType.Tick"/>).</param>
    /// <param name="Tick">The tick.</param>
    /// <param name="At">Real time of the tick.</param>
    [Governance.ExternalShape]
    private sealed record TickRecord(TraceLogLineType Type, ulong Tick, DateTimeOffset At);

    public static string FormatChunkMeta(
        string? projectStableKey,
        Guid runId,
        Guid buildId,
        int? processId,
        ulong chunkStartTick,
        ulong chunkEndTickInclusive,
        DateTimeOffset startedAt,
        ObservationSetRef? currentSet = null)
        => Serialize(new ChunkMetaRecord(TraceLogLineType.Meta, projectStableKey, runId, buildId, processId, [chunkStartTick, chunkEndTickInclusive], startedAt, currentSet));

    /// <summary>Row for the real time of a tick without execution (only in Recording extracts). Written before the other rows of the tick.</summary>
    public static string FormatTick(ulong tick, DateTimeOffset at)
        => Serialize(new TickRecord(TraceLogLineType.Tick, tick, at));

    /// <summary>Row for the boundary up to which chunks were deleted because the retained count was exceeded (only in the session trace-log).</summary>
    public static string FormatRotated(ulong deletedThroughTick)
        => Serialize(new RotatedRecord(TraceLogLineType.Rotated, deletedThroughTick));

    public static string FormatHit(ProjectInstrumentationMap map, ulong tick, TraceHitEntry hit)
        => Serialize(ToHitRecord(map, tick, hit));


    /// <summary>JSON element of the same shape as a hit row (holds the latest recorded values at the start of a Recording, written and read in the same way as hit rows).</summary>
    internal static JsonElement ToHitElement(ProjectInstrumentationMap map, ulong tick, TraceHitEntry hit)
        => JsonSerializer.SerializeToElement(ToHitRecord(map, tick, hit), SerializerOptions);

    /// <summary>The inverse of <see cref="ToHitElement"/>. Reads by the same rules as hit rows, and gives an unreadable result if it cannot be read.</summary>
    internal static ReadResult<TraceLogHitLine> ParseHitElement(JsonElement element)
    {
        try
        {
            return ParseHit(element) is TraceLogHitLine hit
                ? ReadResult<TraceLogHitLine>.Read(hit)
                : ReadResult<TraceLogHitLine>.Unreadable("The element does not have the shape of a hit line.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return ReadResult<TraceLogHitLine>.Unreadable(ex.Message);
        }
    }

    private static HitRecord ToHitRecord(ProjectInstrumentationMap map, ulong tick, TraceHitEntry hit)
    {
        var (file, line, method) = ResolvePosition(map, hit.StatementId);

        // Keep the value tree with its order and duplicate names (a form from which a Recording can fully restore VariableNode; for what cannot be evaluated, summary has the representation too).
        return new HitRecord(tick, hit.Seq, hit.At, hit.StatementId, file, line, method, hit.ThreadId, hit.ExecutionNodeId == 0 ? null : hit.ExecutionNodeId,
            ToValueRecords(hit.Locals), hit.WatchExpressions.Count == 0 ? null : ToValueRecords(hit.WatchExpressions), hit.LocalsNotRecorded ? true : null);
    }

    // Reads a hit row (a row without type). If a required field, or a name or summary in the value tree, is missing, the row is broken.
    private static TraceLogLine ParseHit(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !RequiredJsonProperties.HasAll(root, "tick", "seq", "at", "stmtId", "thread", "locals")
            || !AreValueNodesComplete(root.GetProperty("locals"))
            || (root.TryGetProperty("watchExpressions", out var watchExpressions) && !AreValueNodesComplete(watchExpressions)))
        {
            return TraceLogBrokenLine.Instance;
        }

        var hit = root.Deserialize<HitRecord>(SerializerOptions);
        if (hit == null)
        {
            return TraceLogBrokenLine.Instance;
        }

        var locals = ToVariableNodes(hit.Locals);
        return new TraceLogHitLine(
            hit.Tick, hit.Seq, hit.At, hit.StmtId, hit.Thread, locals, hit.WatchExpressions is null ? [] : ShareWithLocals(ToVariableNodes(hit.WatchExpressions), locals), hit.Node ?? 0,
            hit.LocalsNotRecorded == true);
    }

    /// <summary>
    /// Replaces the evaluation results whose content is entirely the same as an element of Locals (the expression is the Locals variable itself) with the same instance as in Locals (the rule of <see cref="TraceHitEntry.WatchExpressions"/>).
    /// </summary>
    /// <remarks>The file has the values written out, so they are shared here to avoid holding duplicates when read back. Only those with the same content are shared, so readers see no difference.</remarks>
    private static IReadOnlyList<VariableNode> ShareWithLocals(IReadOnlyList<VariableNode> watchExpressions, IReadOnlyList<VariableNode> locals)
    {
        if (watchExpressions is not VariableNode[] nodes)
        {
            return watchExpressions;
        }

        for (var i = 0; i < nodes.Length; i++)
        {
            for (var j = 0; j < locals.Count; j++)
            {
                if (HasSameContent(nodes[i], locals[j]))
                {
                    nodes[i] = locals[j];
                    break;
                }
            }
        }

        return nodes;
    }

    private static bool HasSameContent(VariableNode a, VariableNode b)
        => a.Children.Count == 0 && b.Children.Count == 0 && a == b with { Children = a.Children };

    private static IReadOnlyList<ValueRecord> ToValueRecords(IReadOnlyList<VariableNode> nodes)
    {
        var records = new ValueRecord[nodes.Count];
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            records[i] = new ValueRecord(
                node.Name,
                node.TypeName.Length == 0 ? null : node.TypeName,
                node.Kind == VariableKind.Unspecified ? null : node.Kind,
                node.Summary,
                node.EvaluationStatus == EvaluationStatus.Ok ? null : node.EvaluationStatus,
                node.IsNonPublic ? true : null,
                node.ChildCastTypeName.Length == 0 ? null : node.ChildCastTypeName,
                node.NeedsCast ? true : null,
                node.Children.Count == 0 ? null : ToValueRecords(node.Children),
                node.Sequence is not { } sequence
                    ? null
                    : new SequenceRecord(sequence.Status, sequence.Count, sequence.More ? true : null, sequence.Detail.Length == 0 ? null : sequence.Detail),
                node.OriginalLength,
                node.IsNodeLimited ? true : null);
        }

        return records;
    }

    private static IReadOnlyList<VariableNode> ToVariableNodes(IReadOnlyList<ValueRecord>? records)
    {
        if (records is null || records.Count == 0)
        {
            return [];
        }

        var nodes = new VariableNode[records.Count];
        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];

            // The writer always writes the name and summary. A node missing them makes the row broken, and the whole row is skipped.
            if (record?.Name is null || record.Summary is null)
            {
                throw new JsonException("A value node without a name or a summary.");
            }

            nodes[i] = new VariableNode(
                record.Name,
                record.Type ?? string.Empty,
                record.Summary,
                record.Kind ?? VariableKind.Unspecified,
                ToVariableNodes(record.Children),
                record.Status ?? EvaluationStatus.Ok,
                record.NonPublic == true,
                record.ChildCastType ?? string.Empty,
                record.NeedsCast == true,
                record.Sequence is not { } sequence
                    ? null
                    : new SequenceState(sequence.Status, sequence.Count, sequence.More == true, sequence.Detail ?? string.Empty),
                record.OriginalLength,
                record.NodeLimited == true);
        }

        return nodes;
    }

    /// <summary>Makes one window of loss into one row. origin is where it was discarded (source = the debuggee side / debugger = tick processing / writer = writing), and reason is the reason within it.</summary>
    /// <remarks>tick is the tick the report belongs to (for restoring a Recording). The continuous session output has no tick it belongs to, so null = omitted.</remarks>
    public static string FormatLost(
        LostOrigin origin, LostReason reason, ulong fromTick, ulong toTick, long count, ulong? tick = null, LostKind? kind = null, DateTimeOffset? at = null, ulong? firstSeq = null)
        => Serialize(new LostRecord(TraceLogLineType.Lost, origin, reason, kind, fromTick, toTick, count, tick, at, firstSeq));

    /// <summary>Makes one Observation Loss carried on a tick into a lost row. Even if the kind is unknown, "N were discarded in this window" is written as a fact, and only the kind label is dropped.</summary>
    /// <remarks>A Recording attaches the tick it belongs to and its real time (so that a tick with only losses has a time too when read back).</remarks>
    public static string FormatLoss(ObservationLossEntry loss, ulong? tick = null, DateTimeOffset? tickAt = null)
        => FormatLost(ToLostOrigin(loss.Origin), LostReasonOf(loss), loss.FromTickSeq, loss.ToTickSeq, loss.Count, tick, LostKindOf(loss), tickAt, loss.FirstSeq);

    public static LostOrigin ToLostOrigin(ObservationLossOrigin origin)
        => origin == ObservationLossOrigin.Source ? LostOrigin.Source : LostOrigin.Debugger;

    /// <summary>reason of an Observation Loss carried on a tick (the same vocabulary for the session writer and Recordings). For source, the kind represents the reason.</summary>
    public static LostReason LostReasonOf(ObservationLossEntry loss)
        => loss.Origin == ObservationLossOrigin.Source
            ? SourceLostReason(loss.Kind)
            : loss.Reason switch
            {
                ObservationLossReason.UnknownTraceEventKind => LostReason.UnknownTraceEventKind,
                ObservationLossReason.OversizedExecutedBits => LostReason.OversizedExecutedBits,
                ObservationLossReason.ProcessingFailed => LostReason.ProcessingFailed,
                ObservationLossReason.ExecutionNodeLimit => LostReason.ExecutionNodeLimit,
                _ => LostReason.Unspecified,
            };

    /// <summary>kind, which only debugger rows have.</summary>
    public static LostKind? LostKindOf(ObservationLossEntry loss)
        => loss.Origin == ObservationLossOrigin.Source
            ? null
            : loss.Kind switch
            {
                ObservationLossKind.TraceEvent => LostKind.TraceEvent,
                ObservationLossKind.ExecutionActivity => LostKind.ExecutionActivity,
                ObservationLossKind.ExecutionNode => LostKind.ExecutionNode,
                _ => LostKind.Unspecified,
            };

    /// <summary>Turns a lost row back into an Observation Loss carried on a tick (the inverse of <see cref="FormatLoss"/>). writer rows are not carried on ticks, so null.</summary>
    public static ObservationLossEntry? ToLossEntry(TraceLogLostLine lost, Guid buildId)
        => lost.Origin switch
        {
            LostOrigin.Source => ObservationLossEntry.FromSource(buildId, ParseSourceLostReason(lost.Reason), lost.FromTick, lost.ToTick, lost.Count, lost.FirstSeq),
            LostOrigin.Debugger => new ObservationLossEntry(
                buildId,
                ObservationLossOrigin.Debugger,
                lost.Kind switch
                {
                    LostKind.TraceEvent => ObservationLossKind.TraceEvent,
                    LostKind.ExecutionActivity => ObservationLossKind.ExecutionActivity,
                    LostKind.ExecutionNode => ObservationLossKind.ExecutionNode,
                    _ => ObservationLossKind.Unspecified,
                },
                lost.Reason switch
                {
                    LostReason.UnknownTraceEventKind => ObservationLossReason.UnknownTraceEventKind,
                    LostReason.OversizedExecutedBits => ObservationLossReason.OversizedExecutedBits,
                    LostReason.ExecutionNodeLimit => ObservationLossReason.ExecutionNodeLimit,
                    _ => ObservationLossReason.ProcessingFailed,
                },
                lost.FromTick,
                lost.ToTick,
                lost.Count),
            _ => null,
        };

    /// <summary>Maps the kind of a Source Loss to the reason vocabulary of lost rows (the session writer and Recordings use the same vocabulary).</summary>
    public static LostReason SourceLostReason(ObservationLossKind kind)
        => kind switch
        {
            ObservationLossKind.TraceEvent => LostReason.EventBuffer,
            ObservationLossKind.Internal => LostReason.Internal,
            _ => LostReason.Unspecified,
        };

    /// <summary>Makes one trace event into one row (hit, wait start, wait end).</summary>
    public static string FormatEvent(ProjectInstrumentationMap map, ulong tick, TraceEventEntry traceEvent)
    {
        switch (traceEvent)
        {
            case TraceHitEntry hit:
                return FormatHit(map, tick, hit);

            case WaitStartEntry start:
            {
                var (file, line, method) = ResolvePosition(map, start.StatementId);
                return Serialize(new WaitStartRecord(
                    TraceLogLineType.WaitStart, tick, start.Seq, start.At, start.StatementId, file, line, method, start.ThreadId, NodeOrNull(start.ExecutionNodeId), start.LimitMs));
            }

            case WaitEndEntry end:
            {
                var (file, line, method) = ResolvePosition(map, end.StatementId);
                return Serialize(new WaitEndRecord(
                    TraceLogLineType.WaitEnd, tick, end.Seq, end.At, end.StatementId, file, line, method, end.ThreadId, NodeOrNull(end.ExecutionNodeId), end.Reason, end.WaitedMs, end.LimitMs));
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(traceEvent), traceEvent.GetType().Name, "Unknown trace event type.");
        }
    }

    /// <summary>Makes the held list into one row (when the list changed in the tick; an empty list is written too).</summary>
    public static string FormatHeld(ulong tick, DateTimeOffset tickAt, IReadOnlyDictionary<int, HeldStatement> held)
        => Serialize(new HeldRecord(TraceLogLineType.Held, tick, tickAt, ToHeldThreadRecords(held)));

    public static string FormatCurrentSet(ulong tick, DateTimeOffset tickAt, ObservationSetRef currentSet)
        => Serialize(new CurrentSetRecord(TraceLogLineType.CurrentSet, tick, tickAt, currentSet.SetId, currentSet.Name));

    /// <summary>Turns held into the sequence of threads of a row (in statement order, and in thread order within the same statement). The state at the start of a Recording is written in the same shape too.</summary>
    internal static IReadOnlyList<HeldThreadRecord> ToHeldThreadRecords(IReadOnlyDictionary<int, HeldStatement> held)
        => [.. held.Values
            .OrderBy(statement => statement.StatementId)
            .SelectMany(statement => statement.Threads.Select(thread => new HeldThreadRecord(
                statement.StatementId, thread.ThreadId, NodeOrNull(thread.ExecutionNodeId), thread.Since, thread.LimitMs, thread.StartSeq)))];

    /// <summary>The inverse of <see cref="ToHeldThreadRecords"/>. Turns the sequence of threads of a row into held per statement.</summary>
    internal static IReadOnlyDictionary<int, HeldStatement> ToHeld(IReadOnlyList<HeldThreadRecord> threads)
        => threads
            .GroupBy(thread => thread.StmtId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    HeldThread[] heldThreads = [.. group.Select(thread => new HeldThread(thread.Thread, thread.Node ?? 0, thread.Since, thread.LimitMs, thread.StartSeq)).OrderBy(thread => thread.ThreadId)];
                    return new HeldStatement(group.Key, heldThreads, heldThreads.Min(thread => thread.Since));
                });

    private static long? NodeOrNull(long executionNodeId) => executionNodeId == 0 ? null : executionNodeId;

    internal static (string File, int Line, string Method) ResolvePosition(ProjectInstrumentationMap map, int statementId)
    {
        if ((uint)statementId >= (uint)map.StatementMappings.Count)
        {
            return (string.Empty, 0, string.Empty);
        }

        var statement = map.StatementMappings[statementId];
        if ((uint)statement.FileId >= (uint)map.FileMappings.Count)
        {
            return (string.Empty, statement.Span.StartLine, string.Empty);
        }

        var file = map.FileMappings[statement.FileId];
        var method = (uint)statement.MethodId < (uint)file.MethodMappings.Count
            ? file.MethodMappings[statement.MethodId].MethodName
            : string.Empty;
        return (file.FileRelativePath.Replace('\\', '/'), statement.Span.StartLine, method);
    }

    /// <summary>Base of the parse results (trace event / held / currentSet / tick / lost / broken row). The writers of the meta (session writer / Recording formatter) have the parsing of the meta.</summary>
    internal abstract record TraceLogLine;

    /// <summary>Common part of the trace event rows (hit, wait start, wait end). <see cref="ToEntry"/> attaches the build and turns it back into a trace event.</summary>
    internal abstract record TraceLogEventLine(ulong Tick) : TraceLogLine
    {
        public abstract TraceEventEntry ToEntry(Guid buildId);
    }

    /// <summary>hit row. Locals and WatchExpressions are the complete inverse mapping of the written value tree (including order, duplicate names, children, and evaluation status).</summary>
    internal sealed record TraceLogHitLine(
        ulong Tick, ulong Seq, DateTimeOffset At, int StmtId, int Thread, IReadOnlyList<VariableNode> Locals, IReadOnlyList<VariableNode> WatchExpressions, long ExecutionNodeId = 0, bool LocalsNotRecorded = false)
        : TraceLogEventLine(Tick)
    {
        public override TraceEventEntry ToEntry(Guid buildId) => ToHitEntry(buildId);

        public TraceHitEntry ToHitEntry(Guid buildId)
            => new(buildId, StmtId, Thread, At, Locals, ExecutionNodeId, Seq) { WatchExpressions = WatchExpressions, LocalsNotRecorded = LocalsNotRecorded };
    }

    internal sealed record TraceLogWaitStartLine(ulong Tick, ulong Seq, DateTimeOffset At, int StmtId, int Thread, int? LimitMs, long ExecutionNodeId = 0) : TraceLogEventLine(Tick)
    {
        public override TraceEventEntry ToEntry(Guid buildId) => new WaitStartEntry(buildId, StmtId, Thread, At, LimitMs, ExecutionNodeId, Seq);
    }

    internal sealed record TraceLogWaitEndLine(
        ulong Tick, ulong Seq, DateTimeOffset At, int StmtId, int Thread, WaitEndReason Reason, int WaitedMs, int? LimitMs, long ExecutionNodeId = 0) : TraceLogEventLine(Tick)
    {
        public override TraceEventEntry ToEntry(Guid buildId) => new WaitEndEntry(buildId, StmtId, Thread, At, Reason, WaitedMs, LimitMs, ExecutionNodeId, Seq);
    }

    internal sealed record TraceLogHeldLine(ulong Tick, DateTimeOffset At, IReadOnlyDictionary<int, HeldStatement> Held) : TraceLogLine;

    internal sealed record TraceLogCurrentSetLine(ulong Tick, DateTimeOffset At, ObservationSetRef CurrentSet) : TraceLogLine;

    /// <summary>tick row. Real time of a tick without execution.</summary>
    internal sealed record TraceLogTickLine(ulong Tick, DateTimeOffset At) : TraceLogLine;

    internal sealed record TraceLogLostLine(
        LostOrigin Origin, LostReason Reason, LostKind? Kind, ulong FromTick, ulong ToTick, long Count, ulong? Tick, DateTimeOffset? At = null, ulong? FirstSeq = null) : TraceLogLine;

    /// <summary>An unreadable row (broken JSON, a missing required field, or an unknown kind). The caller counts it (never skips it silently).</summary>
    internal sealed record TraceLogBrokenLine : TraceLogLine
    {
        public static readonly TraceLogBrokenLine Instance = new();
    }

    /// <summary>Reads one row of trace-log (the inverse mapping of the same schema knowledge as the write side). null for a meta row, and <see cref="TraceLogBrokenLine"/> for an unreadable row.</summary>
    /// <remarks>A row missing a required field (tick, number, time, statementId, thread, name and summary in the value tree, waited time of a wait end, list of held, window and count of lost) is a broken row, never filled with the default values of the type.</remarks>
    public static TraceLogLine? TryParseLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            // A row is an object, and type is a string (if present). A row of a different shape is a broken row that the writer does not make.
            if (root.ValueKind != JsonValueKind.Object)
            {
                return TraceLogBrokenLine.Instance;
            }

            // Only hit rows have no type (a convention of the writer to save the size of the dominant rows).
            if (!root.TryGetProperty("type", out var typeProperty))
            {
                return ParseHit(root);
            }

            if (typeProperty.ValueKind != JsonValueKind.String
                || !ExternalVocabulary.TryParse<TraceLogLineType>(typeProperty.GetString(), out var type))
            {
                return TraceLogBrokenLine.Instance;
            }

            switch (type)
            {
                case TraceLogLineType.Meta:
                    return null;

                case TraceLogLineType.WaitStart:
                {
                    if (!RequiredJsonProperties.HasAll(root, "tick", "seq", "at", "stmtId", "thread"))
                    {
                        return TraceLogBrokenLine.Instance;
                    }

                    var start = root.Deserialize<WaitStartRecord>(SerializerOptions);
                    return start == null
                        ? TraceLogBrokenLine.Instance
                        : new TraceLogWaitStartLine(start.Tick, start.Seq, start.At, start.StmtId, start.Thread, start.LimitMs, start.Node ?? 0);
                }

                case TraceLogLineType.WaitEnd:
                {
                    // A missing reason field or an unknown string is Unspecified (that the thread left is kept as a fact). A row without the waited time is broken.
                    if (!RequiredJsonProperties.HasAll(root, "tick", "seq", "at", "stmtId", "thread", "waitedMs"))
                    {
                        return TraceLogBrokenLine.Instance;
                    }

                    var end = root.Deserialize<WaitEndRecord>(SerializerOptions);
                    return end == null
                        ? TraceLogBrokenLine.Instance
                        : new TraceLogWaitEndLine(end.Tick, end.Seq, end.At, end.StmtId, end.Thread, end.Reason, end.WaitedMs, end.LimitMs, end.Node ?? 0);
                }

                case TraceLogLineType.Held:
                {
                    if (!RequiredJsonProperties.HasAll(root, "tick", "at", "threads"))
                    {
                        return TraceLogBrokenLine.Instance;
                    }

                    var held = root.Deserialize<HeldRecord>(SerializerOptions);
                    return held?.Threads is null || held.Threads.Any(thread => thread is null || thread.Node is <= 0)
                        ? TraceLogBrokenLine.Instance
                        : new TraceLogHeldLine(held.Tick, held.At, ToHeld(held.Threads));
                }

                case TraceLogLineType.CurrentSet:
                {
                    if (!RequiredJsonProperties.HasAll(root, "tick", "at", "setId", "name"))
                    {
                        return TraceLogBrokenLine.Instance;
                    }

                    var set = root.Deserialize<CurrentSetRecord>(SerializerOptions);
                    return set is not { SetId.Length: > 0, Name: not null }
                        ? TraceLogBrokenLine.Instance
                        : new TraceLogCurrentSetLine(set.Tick, set.At, new ObservationSetRef(set.SetId, set.Name));
                }

                case TraceLogLineType.Tick:
                {
                    if (!RequiredJsonProperties.HasAll(root, "tick", "at"))
                    {
                        return TraceLogBrokenLine.Instance;
                    }

                    var tick = root.Deserialize<TickRecord>(SerializerOptions);
                    return tick == null ? TraceLogBrokenLine.Instance : new TraceLogTickLine(tick.Tick, tick.At);
                }

                case TraceLogLineType.Lost:
                {
                    if (!RequiredJsonProperties.HasAll(root, "origin", "reason", "fromTick", "toTick", "count"))
                    {
                        return TraceLogBrokenLine.Instance;
                    }

                    // An unknown string in origin is a JsonException (a broken row). An unknown string in reason or kind becomes Unspecified, and the count is kept.
                    var lost = root.Deserialize<LostRecord>(SerializerOptions);
                    return lost == null
                        ? TraceLogBrokenLine.Instance
                        : new TraceLogLostLine(
                            lost.Origin,
                            lost.Reason,
                            lost.Kind,
                            lost.FromTick,
                            lost.ToTick,
                            lost.Count,
                            lost.Tick,
                            lost.At,
                            lost.FirstSeq);
                }

                default:
                    return TraceLogBrokenLine.Instance;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return TraceLogBrokenLine.Instance;
        }
    }

    // A node of the value tree requires a name and summary (for type, kind, status, and so on, the meaning of omission is defined). If there are children, follow them by the same rule.
    private static bool AreValueNodesComplete(JsonElement nodes)
    {
        if (nodes.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var node in nodes.EnumerateArray())
        {
            if (!RequiredJsonProperties.HasAll(node, "name", "summary"))
            {
                return false;
            }

            if (node.TryGetProperty("children", out var children) && children.ValueKind != JsonValueKind.Null && !AreValueNodesComplete(children))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Turns the reason of a lost row back into the kind of a Source Loss (the inverse of <see cref="SourceLostReason"/>).</summary>
    public static ObservationLossKind ParseSourceLostReason(LostReason reason)
        => reason switch
        {
            LostReason.EventBuffer => ObservationLossKind.TraceEvent,
            LostReason.Internal => ObservationLossKind.Internal,
            _ => ObservationLossKind.Unspecified,
        };

    private static string Serialize<T>(T record) => JsonSerializer.Serialize(record, SerializerOptions) + "\n";
}
