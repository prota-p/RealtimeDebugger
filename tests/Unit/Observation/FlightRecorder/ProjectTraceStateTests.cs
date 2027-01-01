using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>
/// Folding of the derived state of Layer 2 (the Latest Recorded Value per statement, held, Waited Statement). The LIVE increments and the forward pass of a seek share the same implementation, so this is the only authority on the rules.
/// </summary>
/// <remarks>The entrance is always the main recording path (<see cref="ProjectFlightRecorder.RecordTraceTick"/>); internal parts are not poked directly.</remarks>
public sealed class ProjectTraceStateTests
{
    private const int StatementCount = 4;
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-00000000000c");

    /// <summary>held is replaced by the list the debuggee sent (finite and infinite are not distinguished). A held thread has the node where it stopped and the start number. An empty list clears it.</summary>
    [Fact]
    public void RecordTraceTick_ShouldReplaceHeld_WithTheSentList()
    {
        var recorder = CreateRecorder();

        recorder.RecordTraceTick(10, TimeOf(10), [], [], HeldLists.Of(Held(0, 9, since: 10, startSeq: 1), Held(0, 7, since: 11, startSeq: 2, nodeId: 5, limitMs: 500)));
        var held = Assert.Single(recorder.CurrentHeld.Values);
        Assert.Equal([7, 9], held.Threads.Select(thread => thread.ThreadId));
        Assert.Equal((5L, 500, 2ul), (held.Threads[0].ExecutionNodeId, held.Threads[0].LimitMs, held.Threads[0].StartSeq));
        Assert.Equal(TimeOf(10), held.Since);

        recorder.RecordTraceTick(11, TimeOf(11), [], [], HeldLists.Of(Held(0, 9, since: 10, startSeq: 1)));
        Assert.Equal([9], Assert.Single(recorder.CurrentHeld.Values).Threads.Select(thread => thread.ThreadId));

        recorder.RecordTraceTick(12, TimeOf(12), [], [], HeldLists.Of());
        Assert.Empty(recorder.CurrentHeld);
    }

    /// <summary>A tick without a list (null) does not change held. Wait events alone do not add to or subtract from held (the list is correct even if lines are dropped).</summary>
    [Fact]
    public void RecordTraceTick_ShouldKeepHeld_WhenNoListIsSent()
    {
        var recorder = CreateRecorder();
        recorder.RecordTraceTick(10, TimeOf(10), [Start(0, 7)], [], HeldLists.Of(Held(0, 7, since: 10, startSeq: 1)));
        var before = recorder.CurrentHeld;

        recorder.RecordTraceTick(11, TimeOf(11), [Start(1, 9), End(1, 9, waitedMs: 250)], []);

        Assert.Same(before, recorder.CurrentHeld);
    }

    /// <summary>A list identical to the previous one is not recorded (a record has held only when it changed).</summary>
    [Fact]
    public void RecordTraceTick_ShouldNotRecordHeld_WhenTheListIsUnchanged()
    {
        var recorder = CreateRecorder();
        recorder.RecordTraceTick(10, TimeOf(10), [], [], HeldLists.Of(Held(0, 7, since: 10, startSeq: 1)));

        recorder.RecordTraceTick(11, TimeOf(11), [Hit(1, "x")], [], HeldLists.Of(Held(0, 7, since: 10, startSeq: 1)));

        var records = recorder.Capture().TraceTickRecords;
        Assert.NotNull(records.Single(record => record.TickSeq == 10).Held);
        Assert.Null(records.Single(record => record.TickSeq == 11).Held);
    }

    /// <summary>The current set reported for the first time is the state at the start of the record and is not recorded. Only the ticks where the id changed are recorded (a change of only the name is not a switch).</summary>
    [Fact]
    public void RecordTraceTick_ShouldRecordTheCurrentSet_OnlyWhenItSwitches()
    {
        var recorder = CreateRecorder();

        recorder.RecordTraceTick(10, TimeOf(10), [Hit(1, "x")], [], currentSet: new ObservationSetRef("default", "default"));
        recorder.RecordTraceTick(11, TimeOf(11), [], [], currentSet: new ObservationSetRef("default", "Renamed"));
        recorder.RecordTraceTick(12, TimeOf(12), [], [], currentSet: new ObservationSetRef("checkout", "Checkout"));
        recorder.RecordTraceTick(13, TimeOf(13), [Hit(1, "y")], [], currentSet: new ObservationSetRef("checkout", "Checkout"));

        var records = recorder.Capture().TraceTickRecords;
        Assert.Equal([10ul, 12ul, 13ul], records.Select(record => record.TickSeq));
        Assert.Equal([null, "checkout", null], records.Select(record => record.CurrentSet?.SetId));
        Assert.Equal(new ObservationSetRef("checkout", "Checkout"), recorder.CurrentSet);
    }

    /// <summary>
    /// Waited Statement is the current value per statement built from wait ends (the same for finite and infinite). If the same statement finishes waiting several times in the same tick, the last by number is taken,
    /// and in a tick without wait ends the dictionary is not rebuilt.
    /// </summary>
    [Fact]
    public void RecordTraceTick_ShouldKeepLastWaitEndPerStatement_AndSurviveTicksWithoutWaitEnds()
    {
        var recorder = CreateRecorder();

        recorder.RecordTraceTick(10, TimeOf(10), [End(1, 9, waitedMs: 250), End(1, 7, waitedMs: 120), Start(0, 3)], []);
        var waited = Assert.Single(recorder.CurrentWaited.Values);
        Assert.Equal((1, 10ul, 7, 120, DateTimeOffset.UnixEpoch), (waited.StatementId, waited.TickSeq, waited.ThreadId, waited.WaitMs, waited.At));

        var before = recorder.CurrentWaited;
        recorder.RecordTraceTick(11, TimeOf(11), [Hit(1, "x"), Start(0, 4)], []);
        Assert.Same(before, recorder.CurrentWaited);

        recorder.RecordTraceTick(12, TimeOf(12), [End(2, 9, waitedMs: 40, reason: WaitEndReason.Resume)], []);
        Assert.Equal([1, 2], recorder.CurrentWaited.Keys.Order());
        Assert.Equal(10ul, recorder.CurrentWaited[1].TickSeq);
    }

    /// <summary>A wait end with a statement id inconsistent with the Map is not folded (treated the same as a hit).</summary>
    [Fact]
    public void RecordTraceTick_ShouldIgnoreWaitEnds_OutsideInstrumentationMap()
    {
        var recorder = CreateRecorder();
        var before = recorder.CurrentWaited;

        recorder.RecordTraceTick(10, TimeOf(10), [End(99, 9, waitedMs: 250)], []);

        Assert.Same(before, recorder.CurrentWaited);
    }

    /// <summary>The Waited Statement of a snapshot is folded as of T (wait ends after T are not included). It is the same folding as the live current value.</summary>
    [Fact]
    public void CaptureSnapshot_ShouldFoldWaitedUpToTheTick()
    {
        var recorder = CreateRecorder();
        recorder.RecordTraceTick(10, TimeOf(10), [End(1, 9, waitedMs: 250)], []);
        recorder.RecordTraceTick(12, TimeOf(12), [End(1, 9, waitedMs: 40)], []);

        Assert.Equal(10ul, Assert.Single(recorder.CaptureSnapshot(11)!.Waited.Values).TickSeq);
        Assert.Equal(12ul, Assert.Single(recorder.CaptureSnapshot(12)!.Waited.Values).TickSeq);
    }

    /// <summary>
    /// If a tick has several hits of the same statement, the last in arrival order becomes the Latest Recorded Value (not in the order of At;
    /// it is the same order as Trace Log and Recording, so "the value of the last line in Trace Log = the value in Watch" always holds).
    /// </summary>
    [Fact]
    public void RecordTraceTick_ShouldTakeLastHitInArrivalOrder_PerStatement()
    {
        var recorder = CreateRecorder();

        recorder.RecordTraceTick(
            10,
            TimeOf(10),
            [Hit(0, "1", threadId: 7, hitAtMs: 20), Hit(1, "b"), Hit(0, "2", threadId: 9, hitAtMs: 10)],
            []);

        var latest = recorder.CurrentLatestTraceOf(0)!;
        Assert.Equal((10ul, "2", 9), (latest.TickSeq, latest.Hit.Locals[0].Summary, latest.Hit.ThreadId));
        Assert.Equal("b", recorder.CurrentLatestTraceOf(1)!.Hit.Locals[0].Summary);
    }

    /// <summary>The changes are "the statements that changed and their values", without duplicate statements (proportional to the number of statements, not hits). The value is the same reference as the current value.</summary>
    [Fact]
    public void RecordTraceTick_ShouldReturnOneChangePerStatement_MatchingTheCurrentValue()
    {
        var recorder = CreateRecorder();

        var changes = recorder.RecordTraceTick(
            10, TimeOf(10), [Hit(0, "1"), Hit(1, "b"), Hit(0, "2")], []);

        Assert.Equal([0, 1], changes.Select(change => change.StatementId).Order());
        foreach (var change in changes)
        {
            Assert.Same(recorder.CurrentLatestTraceOf(change.StatementId), change.Value);
        }
    }

    /// <summary>A hit with a statement id inconsistent with the Map is not folded (a broken tick must not throw). It does not appear in the changes either.</summary>
    [Fact]
    public void RecordTraceTick_ShouldIgnoreHits_OutsideInstrumentationMap()
    {
        var recorder = CreateRecorder();

        var changes = recorder.RecordTraceTick(10, TimeOf(10), [Hit(99, "a")], []);

        Assert.Empty(changes);
        Assert.Null(recorder.CurrentLatestTraceOf(99));
    }

    /// <summary>The Latest Recorded Value remains independently of the history window. Even if the ring evicts, or ticks without hits continue, it stays the last value that arrived.</summary>
    [Fact]
    public void CurrentLatestTrace_ShouldSurviveRingEviction()
    {
        var recorder = CreateRecorder(ringTicks: 2);
        recorder.RecordTraceTick(10, TimeOf(10), [Hit(0, "a")], []);

        // Advances the Layer 1 window to evict the record of tick 10.
        for (ulong tickSeq = 11; tickSeq <= 14; tickSeq++)
        {
            recorder.Record(BitsOf(1), tickSeq, TimeOf(tickSeq));
        }

        Assert.Empty(recorder.Capture().TraceTickRecords);
        Assert.Equal("a", recorder.CurrentLatestTraceOf(0)!.Hit.Locals[0].Summary);
    }

    private static ProjectFlightRecorder CreateRecorder(int ringTicks = 64) =>
        new(StatementCount, new FlightRecorderRetention(ringTicks, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));

    private static WaitStartEntry Start(int statementId, int threadId) =>
        new(BuildId, statementId, threadId, DateTimeOffset.UnixEpoch, LimitMs: null);

    private static WaitEndEntry End(int statementId, int threadId, int waitedMs, WaitEndReason reason = WaitEndReason.Elapsed) =>
        new(BuildId, statementId, threadId, DateTimeOffset.UnixEpoch, reason, waitedMs, LimitMs: reason == WaitEndReason.Elapsed ? waitedMs : null);

    private static (int StatementId, HeldThread Thread) Held(int statementId, int threadId, ulong since, ulong startSeq, long nodeId = 0, int? limitMs = null) =>
        HeldLists.Thread(statementId, threadId, TimeOf(since), startSeq, nodeId, limitMs);

    private static TraceHitEntry Hit(int statementId, string summary, int threadId = 1, int hitAtMs = 0) =>
        new(BuildId, statementId, threadId, DateTimeOffset.UnixEpoch.AddMilliseconds(hitAtMs),
            [new VariableNode("x", "System.Int32", summary, VariableKind.Primitive, [])]);

    private static DateTimeOffset TimeOf(ulong tickSeq) => DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100.0);

    private static int[] BitsOf(params int[] statementIds)
    {
        var words = new int[(StatementCount + 31) / 32];
        foreach (var statementId in statementIds)
        {
            words[statementId / 32] |= 1 << (statementId % 32);
        }

        return words;
    }
}
