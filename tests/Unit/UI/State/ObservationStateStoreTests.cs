using RealtimeDebugger.Observation.Domain.Models.Processes;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Fixtures.Protocol;
using RealtimeDebugger.Tests.Unit.UI.Support;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.Tests.Unit.UI.State;

/// <summary>
/// The observation state store per tab. Reads common to everyone are delegated to the shared part, and the snapshot of the opened Recording and the snapshot pinned in LIVE are held as copies of the tab, one each.
/// Opening another Recording lets go of the previous one (the lease is returned), and it is also returned at the end of the scope (Dispose). The changes of both flow through one Changed.
/// </summary>
public sealed class ObservationStateStoreTests
{
    private static readonly Guid RunId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BuildId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [Fact]
    public async Task OpenRecordingAsync_ShouldPlaceTheRecording_AndReleaseThePreviousOne_WhenAnotherIsOpened()
    {
        var ct = TestContext.Current.CancellationToken;
        var shared = new StubSharedObservationState();
        var leases = new Dictionary<string, CountingLease>();
        shared.OpenHandler = id => Task.FromResult<OpenedRecordingState?>(Opened(id, leases[id] = new CountingLease()));
        using var store = new ObservationStateStore(shared, NullLogger<ObservationStateStore>.Instance);
        var changes = new List<(ObservationChangeKind Kind, string? RecordingId)>();
        store.Changed += change => changes.Add((change.Kind, change.RecordingId));

        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-1", ct));
        Assert.Equal("rec-1", store.OpenedRecording?.RecordingId);

        // The same id stays as is, without asking the shared part.
        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-1", ct));
        Assert.Equal(["rec-1"], shared.OpenCalls);

        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-2", ct));
        Assert.Equal("rec-2", store.OpenedRecording?.RecordingId);
        Assert.Equal(1, leases["rec-1"].Disposed);
        Assert.Equal(0, leases["rec-2"].Disposed);
        Assert.Equal(
            [(ObservationChangeKind.RecordingOpened, "rec-1"), (ObservationChangeKind.RecordingClosed, "rec-1"), (ObservationChangeKind.RecordingOpened, "rec-2")],
            changes);
    }

    /// <summary>The reason it could not be opened is read from the state of the count (lamp): "limit" if at the limit, otherwise "absent or unreadable". Both keep the current one.</summary>
    [Fact]
    public async Task OpenRecordingAsync_ShouldReportTheReason_AndKeepTheCurrentOne_WhenTheSharedPartCannotOpen()
    {
        var ct = TestContext.Current.CancellationToken;
        var shared = new StubSharedObservationState();
        var lease = new CountingLease();
        shared.OpenHandler = id => Task.FromResult<OpenedRecordingState?>(id == "rec-1" ? Opened(id, lease) : null);
        using var store = new ObservationStateStore(shared, NullLogger<ObservationStateStore>.Instance);
        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-1", ct));

        Assert.Equal(RecordingOpenResult.Unavailable, await store.OpenRecordingAsync("rec-2", ct));

        shared.OpenedRecordingUsage = new OpenedRecordingUsage(4, 4);
        Assert.Equal(RecordingOpenResult.LimitReached, await store.OpenRecordingAsync("rec-2", ct));
        Assert.Equal(new OpenedRecordingUsage(4, 4), store.OpenedRecordingUsage);

        Assert.Equal("rec-1", store.OpenedRecording?.RecordingId);
        Assert.Equal(0, lease.Disposed);
    }

    [Fact]
    public async Task Close_AndDispose_ShouldReturnTheLease()
    {
        var ct = TestContext.Current.CancellationToken;
        var shared = new StubSharedObservationState();
        var lease = new CountingLease();
        shared.OpenHandler = id => Task.FromResult<OpenedRecordingState?>(Opened(id, lease));
        var store = new ObservationStateStore(shared, NullLogger<ObservationStateStore>.Instance);
        var closed = 0;
        store.Changed += change => closed += change.Kind == ObservationChangeKind.RecordingClosed ? 1 : 0;
        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-1", ct));

        // Closing an id that is not open does nothing.
        store.CloseRecording("rec-9");
        Assert.Equal(0, closed);

        store.CloseRecording("rec-1");
        Assert.Null(store.OpenedRecording);
        Assert.Equal(1, lease.Disposed);
        Assert.Equal(1, closed);

        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-1", ct));
        store.Dispose();
        Assert.Equal(2, lease.Disposed);
        Assert.Null(store.OpenedRecording);
    }

    [Fact]
    public async Task Changed_ShouldCarryBothSharedAndTabChanges_UntilDisposed()
    {
        var ct = TestContext.Current.CancellationToken;
        var shared = new StubSharedObservationState();
        var store = new ObservationStateStore(shared, NullLogger<ObservationStateStore>.Instance);
        var kinds = new List<ObservationChangeKind>();
        store.Changed += change => kinds.Add(change.Kind);

        shared.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        Assert.Equal([ObservationChangeKind.Tick], kinds);

        // Seeks only its own Recording. Even if the supplier gives null (the tick is outside the recorded range), the previous values are cleared and the display is aligned to T, so `Placed`.
        var source = new StubRecordingHistorySource();
        var captured = new List<ulong>();
        source.SnapshotSource = (_, _, _, tick) =>
        {
            captured.Add(tick);
            return null;
        };
        shared.OpenHandler = id => Task.FromResult<OpenedRecordingState?>(Opened(id, new CountingLease(), source));
        Assert.Equal(RecordingOpenResult.Opened, await store.OpenRecordingAsync("rec-1", ct));
        Assert.Equal(SeekResult.NotAvailable, store.Seek("rec-2", RunId, 5));
        Assert.Empty(captured);
        Assert.Equal(SeekResult.Placed, store.Seek("rec-1", RunId, 5));
        Assert.Equal([5UL], captured);

        // Dispose (the end of the tab) raises no notification, and from then on shared notifications are not relayed either.
        store.Dispose();
        shared.Raise(new ObservationChange(ObservationChangeKind.Tick, RunId));
        Assert.Equal([ObservationChangeKind.Tick, ObservationChangeKind.RecordingOpened, ObservationChangeKind.RecordingSeeked], kinds);
    }

    /// <summary>
    /// The snapshot pinned in LIVE is held as one copy of the tab. Placed at tick T through the same entry point (without a recording), and notifies when placed (not if the content is the same).
    /// The facts of the copy are those of tick T, and current states without a position in time (discarded count, whether alive) are the current values of the shared part. The run of the shared part is not rewritten.
    /// </summary>
    [Fact]
    public void Seek_WithoutRecording_ShouldPlaceThePinnedLiveSnapshot_InTheTabPart()
    {
        var shared = new StubSharedObservationState();
        var (run, recorder) = LiveRun(shared, latest: 10);
        using var store = new ObservationStateStore(shared, NullLogger<ObservationStateStore>.Instance);
        var kinds = new List<ObservationChangeKind>();
        store.Changed += change => kinds.Add(change.Kind);
        Assert.Null(store.PinnedLive);

        Assert.Equal(SeekResult.Placed, store.Seek(null, RunId, 4));
        Assert.Equal(SeekResult.Placed, store.Seek(null, RunId, 4));

        var pinned = store.PinnedLive!.FindRun(RunId)!;
        Assert.Equal((4UL, 10UL), (pinned.TickSeq, store.FindRun(RunId)!.TickSeq));
        Assert.Equal((4UL, 0UL), (pinned.FindProject(BuildId)!.LastHitSeqOfStatement(0), run.FindProject(BuildId)!.LastHitSeqOfStatement(0)));
        Assert.Same(run.FindProject(BuildId)!.Index, pinned.FindProject(BuildId)!.Index);
        Assert.Equal([ObservationChangeKind.LivePinned], kinds);

        // Current states are read from the original (not copied).
        run.FindProject(BuildId)!.AddLoss(3);
        Assert.Equal(3, pinned.FindProject(BuildId)!.LossCount);

        Assert.Equal(SeekResult.Placed, store.Seek(null, RunId, 6));
        Assert.Equal(6UL, store.PinnedLive!.FindRun(RunId)!.TickSeq);

        store.ReleaseLivePin();
        store.ReleaseLivePin();
        Assert.Null(store.PinnedLive);
        Assert.Equal([ObservationChangeKind.LivePinned, ObservationChangeKind.LivePinned, ObservationChangeKind.LivePinReleased], kinds);
        _ = recorder;
    }

    /// <summary>
    /// When the snapshot cannot be rebuilt (the tick left the window, the run ended, there is no run), does not place it, discards the one placed before too, and returns the reason (never keeps holding a copy that cannot be rebuilt).
    /// </summary>
    [Fact]
    public void Seek_WithoutRecording_ShouldDiscardThePin_WhenTheSnapshotCannotBeBuilt()
    {
        var shared = new StubSharedObservationState();
        var (run, recorder) = LiveRun(shared, latest: 10);
        using var store = new ObservationStateStore(shared, NullLogger<ObservationStateStore>.Instance);
        Assert.Equal(SeekResult.Placed, store.Seek(null, RunId, 4));

        for (var tick = 11UL; tick <= 40; tick++)
        {
            Tick(recorder, run, tick);
        }

        Assert.Equal(SeekResult.WindowPassed, store.Seek(null, RunId, 4));
        Assert.Null(store.PinnedLive);

        Assert.Equal(SeekResult.Placed, store.Seek(null, RunId, 35));
        run.MarkTerminated();
        Assert.Equal(SeekResult.RunEnded, store.Seek(null, RunId, 35));
        Assert.Null(store.PinnedLive);

        Assert.Equal(SeekResult.NotAvailable, store.Seek(null, Guid.NewGuid(), 35));
    }

    /// <summary>A running live run (1 statement, hit every tick) and a stub of its window (16 ticks). The facts of the run in the shared part are not written (the latest snapshot is not looked at).</summary>
    private static (RunState Run, ProjectFlightRecorder Recorder) LiveRun(StubSharedObservationState shared, ulong latest)
    {
        var map = InstrumentationMapFactory.Map(buildId: BuildId, projectStableKey: "src/App", files: [InstrumentationMapFactory.File("A.cs")], statements: [InstrumentationMapFactory.Statement(fileId: 0)]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        var recorder = new ProjectFlightRecorder(1, new FlightRecorderRetention(RingTicks: 16, MemoryLimitBytes: 1 << 20, TraceMemoryLimitBytes: 1 << 20, CheckpointIntervalTicks: 0));
        for (var tick = 1UL; tick <= latest; tick++)
        {
            Tick(recorder, run, tick);
        }

        shared.Add(run);
        shared.Window = recorder;
        return (run, recorder);
    }

    private static void Tick(ProjectFlightRecorder recorder, RunState run, ulong tickSeq)
    {
        var at = DateTimeOffset.UnixEpoch.AddMilliseconds(tickSeq * 100.0);
        recorder.Record([1], tickSeq, at);
        run.AdvanceTick(tickSeq, at);
    }

    /// <summary>The snapshot of a run that has a project with 1 statement (without a project, Seek fetches nothing).</summary>
    private static OpenedRecordingState Opened(string recordingId, IDisposable lease, IRecordingHistorySource? source = null)
    {
        var map = InstrumentationMapFactory.Map(buildId: BuildId, projectStableKey: "src/App", files: [InstrumentationMapFactory.File("A.cs")], statements: [InstrumentationMapFactory.Statement(fileId: 0)]);
        var run = new RunState(RunId, new RunSummary(1, "App.exe", string.Empty, string.Empty, string.Empty, DateTimeOffset.UnixEpoch));
        run.MarkTerminated();
        run.GetOrAddProject(BuildId, () => new RunProjectState(BuildId, "App", map, ProjectSourceSnapshot.Unknown));
        var summary = new RecordingSummary(
            recordingId,
            DateTimeOffset.UnixEpoch,
            null,
            [new RecordingRunSummary(RunId, 1, "App.exe", DateTimeOffset.UnixEpoch, null, [new RecordingProjectSummary("App", "src/App", BuildId, 1, 10, BuildSnapshotSource.Complete, BuildSnapshotReason: null)], [], [])]);
        return new OpenedRecordingState(summary, [run], new Dictionary<Guid, IReadOnlyList<RecordingProjectSummary>>(), source ?? new StubRecordingHistorySource(), lease);
    }

    private sealed class CountingLease : IDisposable
    {
        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }
}
