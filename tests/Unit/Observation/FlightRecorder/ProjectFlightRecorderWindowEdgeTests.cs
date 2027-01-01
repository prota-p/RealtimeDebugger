using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Unit.Observation.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.FlightRecorder;

/// <summary>
/// Facts are not mistaken at the edge of the window. A WaitPoint held since before the edge of the window is said to be "held" from the state at the start, into which the evicted records are folded.
/// A record that started midway (this debugger did not receive anything before its first tick) does not claim to be "complete from the start".
/// </summary>
public sealed class ProjectFlightRecorderWindowEdgeTests
{
    private const int StatementCount = 8;
    private static readonly Guid BuildId = Guid.Parse("1b1b1b1b-0000-4000-8000-00000000000e");
    private static readonly DateTimeOffset BaseTime = DateTimeOffset.Parse("2026-11-17T12:00:00+00:00");

    private static ProjectFlightRecorder CreateRecorder(int ringTicks)
        => new(StatementCount, new FlightRecorderRetention(ringTicks, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));

    private static DateTimeOffset TimeOf(ulong tickSeq) => BaseTime.AddMilliseconds(tickSeq * 100.0);

    private static void Tick(ProjectFlightRecorder recorder, ulong tickSeq, IReadOnlyDictionary<int, HeldStatement>? held = null, ObservationSetRef? currentSet = null)
    {
        recorder.Record([0b1], tickSeq, TimeOf(tickSeq));
        recorder.RecordTraceTick(tickSeq, TimeOf(tickSeq), [], [], held, currentSet);
    }

    private static IReadOnlyDictionary<int, HeldStatement> HeldAt(int statementId, ulong sinceTick)
        => HeldLists.Of(HeldLists.Thread(statementId, threadId: 7, TimeOf(sinceTick)));

    [Fact]
    public void Snapshot_ShouldStillSayHeld_WhenTheEnterWasEvictedFromTheWindow()
    {
        var recorder = CreateRecorder(ringTicks: 3);

        // It stops at tick 1, and is evicted from the window by later ticks.
        Tick(recorder, 1, HeldAt(3, sinceTick: 1));
        for (ulong tick = 2; tick <= 6; tick++)
        {
            Tick(recorder, tick);
        }

        // The snapshot is folded from the edge of the window (Baseline). The evicted list is folded into the state at the start, so it does not say "not held".
        var snapshot = recorder.CaptureSnapshot(6)!;
        Assert.Equal([3], snapshot.Held.Keys);
        Assert.Equal(TimeOf(1), snapshot.Held[3].Since);
    }

    [Fact]
    public void History_ShouldCarryTheHeldStateAtTheWindowStart()
    {
        var recorder = CreateRecorder(ringTicks: 2);
        Tick(recorder, 1, HeldAt(3, sinceTick: 1));
        Tick(recorder, 2);
        Tick(recorder, 3);

        // The input of Freeze: the state at the start of the window (written to the Recording as is, and when opened, what was held since before the range is restored).
        var history = recorder.Capture();
        Assert.Equal([3], history.TraceBaseline.Held.Keys);
    }

    [Fact]
    public void RecordStartingMidway_ShouldNotClaimToBeCompleteFromTheStart()
    {
        var recorder = CreateRecorder(ringTicks: 16);

        // This debugger received from tick 40 on (anything before that was sent to another debugger, or lost).
        recorder.MarkStartsAt(40);
        Tick(recorder, 40);

        Assert.Equal(40ul, recorder.CaptureActivityTickHistory(1, 40).RetainedFromTickSeq);
        Assert.Equal(40ul, recorder.CaptureTraceTickHistory(1, 40).RetainedFromTickSeq);
        Assert.True(recorder.CaptureTraceTickHistory(1, 40).IsHeadTruncated);
        Assert.Null(recorder.CaptureSnapshot(10));
    }

    [Fact]
    public void MarkStartsAt_ShouldBeIgnored_OnceTheRecordHasStarted()
    {
        var recorder = CreateRecorder(ringTicks: 16);
        Tick(recorder, 5);

        recorder.MarkStartsAt(40);

        Assert.Equal(0ul, recorder.CaptureActivityTickHistory(1, 5).RetainedFromTickSeq);
    }

    /// <summary>Even if the record of the switch is evicted from the window, the snapshot and the start of the window say the current set (so that it can be read which set the remaining hits are under). A snapshot before the switch says the previous set.</summary>
    [Fact]
    public void Snapshot_ShouldStillSayTheCurrentSet_WhenTheSwitchWasEvictedFromTheWindow()
    {
        var recorder = CreateRecorder(ringTicks: 3);
        Tick(recorder, 1, currentSet: new ObservationSetRef("default", "default"));
        Tick(recorder, 2, currentSet: new ObservationSetRef("checkout", "Checkout"));
        Assert.Equal("default", recorder.CaptureSnapshot(1)!.CurrentSet?.SetId);
        Assert.Equal("checkout", recorder.CaptureSnapshot(2)!.CurrentSet?.SetId);

        for (ulong tick = 3; tick <= 6; tick++)
        {
            Tick(recorder, tick, currentSet: new ObservationSetRef("checkout", "Checkout"));
        }

        Assert.DoesNotContain(recorder.Capture().TraceTickRecords, record => record.CurrentSet != null);
        Assert.Equal("checkout", recorder.CaptureSnapshot(6)!.CurrentSet?.SetId);
        Assert.Equal("checkout", recorder.Capture().TraceBaseline.CurrentSet?.SetId);
    }
}
