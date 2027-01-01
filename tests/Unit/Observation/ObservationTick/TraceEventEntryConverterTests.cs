using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using ProtocolStoppedThread = RealtimeDebugger.Protocol.Messages.StoppedThread;
using ProtocolTraceEvent = RealtimeDebugger.Protocol.Messages.TraceEvent;
using ProtocolTraceHitBody = RealtimeDebugger.Protocol.Messages.TraceHitBody;
using ProtocolVariableNode = RealtimeDebugger.Protocol.Messages.VariableNode;
using ProtocolWatchExpressionValue = RealtimeDebugger.Protocol.Messages.WatchExpressionValue;
using ProtocolWaitEndBody = RealtimeDebugger.Protocol.Messages.WaitEndBody;
using ProtocolWaitEndReason = RealtimeDebugger.Protocol.Messages.WaitEndReason;
using ProtocolWaitStartBody = RealtimeDebugger.Protocol.Messages.WaitStartBody;

namespace RealtimeDebugger.Tests.Unit.Observation.ObservationTick;

/// <summary>Maps trace events and held threads from the sending form to the receiver's form. A trace event of an unknown kind and an end without a waited time are not mapped (the caller counts them as a loss).</summary>
public sealed class TraceEventEntryConverterTests
{
    private const long Micros = 1_700_000_000_123_456;
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-000000000008");
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch.AddTicks(Micros * 10);

    [Fact]
    public void TryConvert_ShouldMapHit_WithSeqNodeAndTimestamp()
    {
        Assert.True(TraceEventEntryConverter.TryConvert(Event(9, 11, seq: 4, node: 3, hit: new ProtocolTraceHitBody()), out var entry));

        var hit = Assert.IsType<TraceHitEntry>(entry);
        Assert.Equal((BuildId, 9, 11, At, 3L, 4UL), (hit.BuildId, hit.StatementId, hit.ThreadId, hit.At, hit.ExecutionNodeId, hit.Seq));
        Assert.Empty(hit.Locals);
    }

    /// <summary>When the expression is a Locals variable itself, the value arrives as an index. The receiver points to the same instance in Locals and holds no duplicate.</summary>
    [Fact]
    public void TryConvert_ShouldPointWatchExpressionAtTheLocal_WhenItArrivesAsLocalIndex()
    {
        var body = new ProtocolTraceHitBody();
        body.Locals.Add(new ProtocolVariableNode { Name = "count", Summary = "1" });
        body.Locals.Add(new ProtocolVariableNode { Name = "order", Summary = "{Order}" });
        body.WatchExpressions.Add(new ProtocolWatchExpressionValue { LocalIndex = 1 });
        body.WatchExpressions.Add(new ProtocolWatchExpressionValue { Node = new ProtocolVariableNode { Name = "order.Total", Summary = "9.5" } });

        Assert.True(TraceEventEntryConverter.TryConvert(Event(9, 11, seq: 4, hit: body), out var entry));

        var hit = Assert.IsType<TraceHitEntry>(entry);
        Assert.Equal(["order", "order.Total"], hit.WatchExpressions.Select(value => value.Name));
        Assert.Same(hit.Locals[1], hit.WatchExpressions[0]);
    }

    /// <summary>An index not in Locals and an element without contents are broken records. The whole hit is not mapped (the caller counts it as a loss).</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(null)]
    public void TryConvert_ShouldRejectHit_WhenWatchExpressionPointsOutsideLocalsOrIsEmpty(int? localIndex)
    {
        var body = new ProtocolTraceHitBody();
        body.Locals.Add(new ProtocolVariableNode { Name = "count", Summary = "1" });
        body.WatchExpressions.Add(localIndex is { } index ? new ProtocolWatchExpressionValue { LocalIndex = index } : new ProtocolWatchExpressionValue());

        Assert.False(TraceEventEntryConverter.TryConvert(Event(9, 11, seq: 4, hit: body), out var entry));
        Assert.Null(entry);
    }

    [Theory]
    [InlineData(250)]
    [InlineData(null)]
    public void TryConvert_ShouldMapWaitStart_WithLimitOnlyWhenFinite(int? limitMs)
    {
        var body = new ProtocolWaitStartBody();
        if (limitMs is { } limit)
        {
            body.LimitMs = limit;
        }

        Assert.True(TraceEventEntryConverter.TryConvert(Event(9, 11, seq: 4, waitStart: body), out var entry));

        Assert.Equal(new WaitStartEntry(BuildId, 9, 11, At, limitMs, Seq: 4), entry);
    }

    [Theory]
    [InlineData(ProtocolWaitEndReason.Elapsed, WaitEndReason.Elapsed)]
    [InlineData(ProtocolWaitEndReason.Resume, WaitEndReason.Resume)]
    [InlineData(ProtocolWaitEndReason.Shutdown, WaitEndReason.Shutdown)]
    [InlineData(ProtocolWaitEndReason.Disconnect, WaitEndReason.Disconnect)]
    // An unset or unknown reason is not turned into a normal value; it is mapped as reason unknown (that the wait ended is a fact)
    [InlineData(ProtocolWaitEndReason.Unspecified, WaitEndReason.Unspecified)]
    [InlineData((ProtocolWaitEndReason)99, WaitEndReason.Unspecified)]
    public void TryConvert_ShouldMapWaitEndReasons(ProtocolWaitEndReason wireReason, WaitEndReason expected)
    {
        Assert.True(TraceEventEntryConverter.TryConvert(
            Event(9, 11, seq: 5, waitEnd: new ProtocolWaitEndBody { Reason = wireReason, WaitedMs = 120 }),
            out var entry));

        Assert.Equal(new WaitEndEntry(BuildId, 9, 11, At, expected, 120, LimitMs: null, Seq: 5), entry);
    }

    // The limit of an ended wait is read the same way as at the start (no field means infinite). It is mapped whatever the reason
    [Theory]
    [InlineData(ProtocolWaitEndReason.Resume)]
    [InlineData(ProtocolWaitEndReason.Elapsed)]
    [InlineData(ProtocolWaitEndReason.Shutdown)]
    [InlineData(ProtocolWaitEndReason.Disconnect)]
    public void TryConvert_ShouldCarryWaitEndLimit_WhateverTheReason(ProtocolWaitEndReason wireReason)
    {
        Assert.True(TraceEventEntryConverter.TryConvert(
            Event(9, 11, seq: 5, waitEnd: new ProtocolWaitEndBody { Reason = wireReason, WaitedMs = 120, LimitMs = 3000 }),
            out var finite));
        Assert.True(TraceEventEntryConverter.TryConvert(
            Event(9, 11, seq: 6, waitEnd: new ProtocolWaitEndBody { Reason = wireReason, WaitedMs = 120 }),
            out var infinite));

        Assert.Equal((3000, (int?)null), (Assert.IsType<WaitEndEntry>(finite).LimitMs, Assert.IsType<WaitEndEntry>(infinite).LimitMs));
    }

    /// <summary>An end without a waited time is a broken record and must not claim to be 0 ms. A trace event without a kind (oneof) is a version mismatch. Neither is mapped.</summary>
    [Fact]
    public void TryConvert_ShouldReject_UnknownKindAndWaitEndWithoutWaitedMs()
    {
        Assert.False(TraceEventEntryConverter.TryConvert(Event(9, 11, seq: 6, waitEnd: new ProtocolWaitEndBody { Reason = ProtocolWaitEndReason.Resume }), out var withoutWaited));
        Assert.False(TraceEventEntryConverter.TryConvert(Event(9, 11, seq: 7), out var withoutKind));

        Assert.Null(withoutWaited);
        Assert.Null(withoutKind);
        Assert.False(TraceEventEntryConverter.HasKnownKind(Event(9, 11, seq: 7)));
    }

    [Fact]
    public void Convert_ShouldMapStoppedThread_WithLimitOnlyWhenFinite()
    {
        var finite = TraceEventEntryConverter.Convert(new ProtocolStoppedThread
        {
            BuildIdGuid = BuildId, StatementId = 9, ThreadId = 11, ExecutionNodeId = 3, SinceUnixMicros = Micros, LimitMs = 500, StartSeq = 4,
        });
        var infinite = TraceEventEntryConverter.Convert(new ProtocolStoppedThread
        {
            BuildIdGuid = BuildId, StatementId = 9, ThreadId = 12, SinceUnixMicros = Micros, StartSeq = 5,
        });

        Assert.Equal(new HeldThread(11, 3, At, 500, 4), finite);
        Assert.Equal(new HeldThread(12, 0, At, null, 5), infinite);
    }

    private static ProtocolTraceEvent Event(
        int statementId,
        int threadId,
        ulong seq,
        long node = 0,
        ProtocolTraceHitBody? hit = null,
        ProtocolWaitStartBody? waitStart = null,
        ProtocolWaitEndBody? waitEnd = null)
    {
        var traceEvent = new ProtocolTraceEvent
        {
            BuildIdGuid = BuildId,
            StatementId = statementId,
            ThreadId = threadId,
            Seq = seq,
            ExecutionNodeId = node,
            TimestampUnixMicros = Micros,
        };
        if (hit != null)
        {
            traceEvent.Hit = hit;
        }
        else if (waitStart != null)
        {
            traceEvent.WaitStart = waitStart;
        }
        else if (waitEnd != null)
        {
            traceEvent.WaitEnd = waitEnd;
        }

        return traceEvent;
    }
}
