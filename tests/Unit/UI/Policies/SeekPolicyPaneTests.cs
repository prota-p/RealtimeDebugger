using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Fixtures.UI;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Support;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.Components.Policies;
using RealtimeDebugger.UI.Projections;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.Policies;

/// <summary>
/// Locks in seeking (an invisible pane) with a stub store and the real renderer (bUnit).
/// "Fit the pinned tick into the range → have the store set the snapshot" (Recording and LIVE), "the two cases where the pin is released in LIVE", and "return to LIVE when the viewed Recording is closed".
/// The way of fitting the tick itself belongs to <c>FocusCarryOverTests</c>.
/// </summary>
public sealed class SeekPolicyPaneTests
{
    private const string RecordingId = "2026-09-09_120000";
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>
    /// Entering without a tick (latest) sets the snapshot of the end of the record. It stays at the latest, and the end tick is not written back to the Focus. Not set again for the same Focus. Set again when a tick is pinned.
    /// </summary>
    [Fact]
    public void EnterRecording_ShouldPlaceTheEnd_WhileLatest_ThenSeekOnce_AndAgainWhenTickIsPinned()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 100, to: 300);
        store.OpenedRecording =opened;
        var captured = new List<ulong>();
        source.SnapshotSource = (_, _, _, tick) =>
        {
            captured.Add(tick);
            return Snapshot(tick);
        };
        context.Render<SeekPolicyPane>();

        focus.EnterRecording(RecordingId, RunId, BuildId, fileIndex: 0, null, null, tickSeq: null);

        Assert.False(focus.IsPinned);
        Assert.Equal([(RecordingId, RunId, 300UL)], store.SeekCalls);
        Assert.Equal([300UL], captured);
        Assert.Equal(300UL, opened.FindRun(RunId)!.TickSeq);

        // The snapshot is not set again when another component of the Focus (statement) changes.
        focus.SelectStatement(1);
        Assert.Single(store.SeekCalls);

        focus.SeekTo(150);
        Assert.Equal([(RecordingId, RunId, 300UL), (RecordingId, RunId, 150UL)], store.SeekCalls);
        Assert.Equal(150UL, opened.FindRun(RunId)!.TickSeq);
    }

    /// <summary>A tick outside the range is fitted to the edge before being set (the Focus is corrected too).</summary>
    [Fact]
    public void SeekOutsideRange_ShouldBeClampedIntoRange()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 100, to: 300);
        source.SnapshotSource = (_, _, _, tick) => Snapshot(tick);
        store.OpenedRecording =opened;
        context.Render<SeekPolicyPane>();

        focus.EnterRecording(RecordingId, RunId, BuildId, 0, null, null, tickSeq: 5);

        Assert.Equal(100UL, focus.TickSeq);
        Assert.Equal([(RecordingId, RunId, 100UL)], store.SeekCalls);
    }

    /// <summary>When the viewed Recording is closed (another Recording was opened), returns to LIVE. The place follows the carry-over rule (if the same run is not live, the first running run, or the last run if none is running).</summary>
    [Fact]
    public void RecordingClosed_ShouldReturnToLive()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 100, to: 300);
        source.SnapshotSource = (_, _, _, tick) => Snapshot(tick);
        store.OpenedRecording =opened;
        var live = new RunState(Guid.NewGuid(), new RunSummary(1, "App.exe", "DEV", "App", string.Empty, DateTimeOffset.UnixEpoch));
        store.Add(live);
        var cut = context.Render<SeekPolicyPane>();
        focus.EnterRecording(RecordingId, RunId, BuildId, 0, null, null, tickSeq: null);

        store.CloseRecording(RecordingId);
        store.Raise(new ObservationChange(ObservationChangeKind.RecordingClosed, Guid.Empty, RecordingId: RecordingId));

        cut.WaitForAssertion(
            () =>
            {
                Assert.Equal(FocusMode.Live, focus.Mode);
                Assert.Null(focus.RecordingId);
                Assert.Equal(live.RunId, focus.RunId);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>
    /// Even when the snapshot cannot be returned (the tick is outside the recorded range of the project), the Focus and the storage location are not broken, and the display is aligned to T.
    /// The project's previous values are cleared, not kept, and it gets the out-of-range mark (never shows values of the previous T as values of the current T).
    /// </summary>
    [Fact]
    public void Seek_ShouldClearTheProjectAndMarkIt_WhenNoSnapshotIsAvailable()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, _) = OpenedRecording(from: 100, to: 300);
        store.OpenedRecording =opened;
        context.Render<SeekPolicyPane>();

        focus.EnterRecording(RecordingId, RunId, BuildId, 0, null, null, tickSeq: null);

        Assert.False(focus.IsPinned);
        Assert.Single(store.SeekCalls);
        var run = opened.FindRun(RunId)!;
        Assert.Equal(300UL, run.TickSeq);
        Assert.Equal(ProjectDisplayGap.OutsideRecordedRange, run.FindProject(BuildId)!.DisplayGap);
    }

    /// <summary>
    /// If setting the snapshot throws midway, does not drop the connection but tells the Focus that "seeking is not in effect" (the lamp of the status bar). It goes out the next time a snapshot can be set.
    /// Also when the failure is inside the reentry caused by fitting the tick into the range, the success of the outer evaluation does not clear it.
    /// </summary>
    [Fact]
    public void SeekFailure_ShouldBeReported_UntilASeekSucceeds()
    {
        using var context = CreateContext(out var store, out var focus);
        var (opened, source) = OpenedRecording(from: 100, to: 300);
        source.SnapshotSource = (_, _, _, tick) => tick == 100 ? throw new InvalidOperationException("broken segment") : Snapshot(tick);
        store.OpenedRecording = opened;
        context.Render<SeekPolicyPane>();

        // Outside the range → fitted to 100 and reentered → the inner replacement throws.
        focus.EnterRecording(RecordingId, RunId, BuildId, 0, null, null, tickSeq: 5);

        Assert.Equal([FocusPolicyKind.Seek], focus.FailingPolicies);

        focus.SeekTo(200);

        Assert.Empty(focus.FailingPolicies);
        Assert.Equal(200UL, opened.FindRun(RunId)!.TickSeq);
    }

    /// <summary>
    /// When a tick is pinned in LIVE, the snapshot of that tick is set in the tab's storage location, and it becomes the read source chosen by the Focus. The live run stays at the latest,
    /// and the current state without a position in time (whether alive) is read from the origin of the copy. Returning to the latest discards the snapshot, and the read source returns to live.
    /// </summary>
    [Fact]
    public void PinInLive_ShouldPlaceTheSnapshotOfThatTick_AndLeaveTheLiveRunAlone()
    {
        using var context = CreateContext(out var store, out var focus);
        var (run, _) = LiveRun(store, latest: 10);
        context.Render<SeekPolicyPane>();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        Assert.Empty(store.SeekCalls);

        focus.SeekTo(4);

        Assert.Equal([((string?)null, RunId, 4UL)], store.SeekCalls);
        var pinned = FocusRuns.Of(store, focus).FindRun(RunId)!;
        Assert.NotSame(run, pinned);
        Assert.Equal((4UL, 10UL), (pinned.TickSeq, run.TickSeq));
        Assert.Equal(4UL, pinned.FindProject(BuildId)!.LastHitSeqOfStatement(0));
        Assert.Equal(At(4), pinned.LastTickAt);
        Assert.True(pinned.IsRunning);
        Assert.Same(pinned, Assert.Single(FocusRuns.Of(store, focus).Runs));

        // Not set again when only the place changes (the content visible to readers is the same).
        var notifications = 0;
        store.Changed += _ => notifications++;
        focus.SelectStatement(0);
        Assert.Equal(0, notifications);

        focus.ReturnToLatest();

        Assert.Null(store.PinnedLive);
        Assert.Same(store, FocusRuns.Of(store, focus));
        Assert.Null(focus.PinRelease);
    }

    [Fact]
    public void PinInLive_BeyondLatest_ShouldBeClampedToLatest_StillPinned()
    {
        using var context = CreateContext(out var store, out var focus);
        LiveRun(store, latest: 10);
        context.Render<SeekPolicyPane>();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        focus.SeekTo(99);

        Assert.Equal(10UL, focus.TickSeq);
        Assert.Equal(10UL, store.PinnedLive!.TickSeq);
    }

    /// <summary>
    /// While the pinned tick is in the window, it stays pinned even as the live tick advances. When it leaves the window, releases the pin, returns to the latest, and puts the reason in a one-time notice
    /// (never fits at the lower end: fitting would make the pinned time advance every tick).
    /// </summary>
    [Fact]
    public void PinInLive_ShouldBeReleased_WhenTheTickLeavesTheWindow()
    {
        using var context = CreateContext(out var store, out var focus);
        var (run, recorder) = LiveRun(store, latest: 10);
        var cut = context.Render<SeekPolicyPane>();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SeekTo(4);

        Tick(recorder, run, 11);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        cut.WaitForAssertion(() => Assert.Equal(2, store.SeekCalls.Count), UnitTimeouts.Hang);
        Assert.Equal((4UL, 4UL), (focus.TickSeq!.Value, store.PinnedLive!.TickSeq!.Value));

        for (var tick = 12UL; tick <= 40; tick++)
        {
            Tick(recorder, run, tick);
        }

        Assert.True(recorder.CaptureActivityTickHistory(0, 0).RetainedFromTickSeq > 4);
        store.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));

        cut.WaitForAssertion(
            () =>
            {
                Assert.False(focus.IsPinned);
                Assert.Equal((FocusPinReleaseReason.WindowPassed, 4UL), (focus.PinRelease!.Reason, focus.PinRelease.TickSeq));
                Assert.Null(store.PinnedLive);
            },
            UnitTimeouts.Hang);
    }

    /// <summary>When trying to pin a tick outside the window (such as from an old link), releases the pin without setting a snapshot.</summary>
    [Fact]
    public void PinInLive_OutsideTheWindow_ShouldBeReleasedAtOnce()
    {
        using var context = CreateContext(out var store, out var focus);
        LiveRun(store, latest: 40);
        context.Render<SeekPolicyPane>();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);

        focus.SeekTo(4);

        Assert.False(focus.IsPinned);
        Assert.Equal(FocusPinReleaseReason.WindowPassed, focus.PinRelease!.Reason);
        Assert.Null(store.PinnedLive);
    }

    /// <summary>
    /// If the run ends while pinned (the window of an ended run cannot be read), releases the pin and returns to the latest. After returning to the latest, the run following rule switches to the successor.
    /// </summary>
    [Fact]
    public void PinInLive_ShouldBeReleased_WhenTheRunEnds_ThenRunFollowTakesOver()
    {
        using var context = CreateContext(out var store, out var focus);
        var (run, _) = LiveRun(store, latest: 10);
        var successor = new RunState(Guid.NewGuid(), new RunSummary(2, "App.exe", "DEV", "App", string.Empty, DateTimeOffset.UnixEpoch.AddSeconds(5)));
        successor.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", run.FindProject(BuildId)!.InstrumentationMap, ProjectSourceSnapshot.Unknown));
        store.Add(successor);
        var cut = context.Render<SeekPolicyPane>();
        var follow = context.Render<RunFollowPolicyPane>();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SeekTo(4);

        run.MarkTerminated();
        store.Raise(new ObservationChange(ObservationChangeKind.RunTerminated, RunId));

        cut.WaitForAssertion(
            () =>
            {
                Assert.False(focus.IsPinned);
                Assert.Equal(FocusPinReleaseReason.RunEnded, focus.PinRelease!.Reason);
                Assert.Null(store.PinnedLive);
            },
            UnitTimeouts.Hang);

        // The change of the Focus on returning to the latest makes run following evaluate again.
        follow.WaitForAssertion(() => Assert.Equal(successor.RunId, focus.RunId), UnitTimeouts.Hang);
    }

    /// <summary>When entering a Recording while pinned in LIVE, the snapshot pinned in LIVE is discarded (the read source changed).</summary>
    [Fact]
    public void EnterRecording_ShouldDiscardTheLivePin()
    {
        using var context = CreateContext(out var store, out var focus);
        LiveRun(store, latest: 10);
        var (opened, source) = OpenedRecording(from: 100, to: 300);
        source.SnapshotSource = (_, _, _, tick) => Snapshot(tick);
        store.OpenedRecording = opened;
        context.Render<SeekPolicyPane>();
        focus.SelectFile(RunId, BuildId, fileIndex: 0);
        focus.SeekTo(4);
        Assert.NotNull(store.PinnedLive);

        focus.EnterRecording(RecordingId, RunId, BuildId, 0, null, null, tickSeq: null);

        Assert.Null(store.PinnedLive);
        Assert.Same(opened, FocusRuns.Of(store, focus));
    }

    private static DateTimeOffset At(ulong tickSeq) => DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100.0);

    /// <summary>A running live run (one statement, hit every tick), and a stub of its Flight Recorder window (16 ticks).</summary>
    private static (RunState Run, ProjectFlightRecorder Recorder) LiveRun(StubObservationState store, ulong latest)
    {
        var map = InstrumentationMapFactory.Map(buildId: BuildId, projectStableKey: "src/App", files: [InstrumentationMapFactory.File("A.cs")], statements: [InstrumentationMapFactory.Statement(fileId: 0)]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", "DEV", "App", string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        var recorder = new ProjectFlightRecorder(1, new FlightRecorderRetention(RingTicks: 16, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        for (var tick = 1UL; tick <= latest; tick++)
        {
            Tick(recorder, run, tick);
        }

        store.Add(run);
        store.ActivityTickHistorySource = (_, _, from, to) => recorder.CaptureActivityTickHistory(from, to);
        store.ObservationSnapshotSource = (_, _, tick) => recorder.CaptureSnapshot(tick);
        return (run, recorder);
    }

    private static void Tick(ProjectFlightRecorder recorder, RunState run, ulong tickSeq)
    {
        recorder.Record([1], tickSeq, At(tickSeq));
        run.AdvanceTick(tickSeq, At(tickSeq));
    }

    private static BunitContext CreateContext(out StubObservationState store, out FocusState focus)
    {
        var context = new BunitContext();
        context.Services.AddLogging();
        context.Services.AddSingleton<IObservationState, StubObservationState>();
        context.Services.AddSingleton<FocusState>();
        store = (StubObservationState)context.Services.GetRequiredService<IObservationState>();
        focus = context.Services.GetRequiredService<FocusState>();
        return context;
    }

    private static (OpenedRecordingState Opened, StubRecordingHistorySource Source) OpenedRecording(ulong from, ulong to)
    {
        var map = InstrumentationMapFactory.Map(buildId: BuildId, projectStableKey: "src/App", files: [InstrumentationMapFactory.File("A.cs")], statements: [InstrumentationMapFactory.Statement(fileId: 0)]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.MarkTerminated();
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        var summary = new RecordingSummary(
            RecordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, from, to, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);
        var source = new StubRecordingHistorySource();
        return (new OpenedRecordingState(summary, [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), source), source);
    }

    /// <summary>Makes, by Observation's folding, a snapshot with one statement hit at tick T.</summary>
    private static ObservationSnapshot Snapshot(ulong tickSeq)
    {
        var recorder = new ProjectFlightRecorder(1, new FlightRecorderRetention(RingTicks: 16, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        recorder.Record([1], tickSeq, DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100.0));
        return recorder.CaptureSnapshot(tickSeq)!;
    }
}
