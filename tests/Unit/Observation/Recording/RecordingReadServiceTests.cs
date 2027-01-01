using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingEquivalenceAssert;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingReadServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Verifies the reading side of a Recording (the list, opening / returning a lease, the 3 Capture entrances) and the round-trip identity of Freeze → open. IO is shared through a fake store. The sharing and limit of leases are in <see cref="RecordingReadServiceLeasesTests"/>.</summary>
public sealed class RecordingReadServiceTests
{
    // ---- Round-trip identity (Freeze → open → equivalent to the live Capture over the same tick range) ----

    [Fact]
    public async Task OpenRecording_ShouldReturnSameRecordsAndSnapshots_AsLiveCapture()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices(flightRecorderRingTicks: 2);

        // Tick 10 is evicted to the Baseline side (this also verifies that lastTickBefore is restored).
        RecordDiff(project, tickSeq: 10, 0, 2);
        RecordTrace(project, tickSeq: 10, events: [Hit(project, statementId: 0, "a0")]);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(
            project,
            tickSeq: 11,
            events:
            [
                Hit(project, statementId: 0, "a1"),
                new WaitStartEntry(project.BuildId, StatementId: 0, ThreadId: 7, TickAt(11), LimitMs: null, ExecutionNodeId: 3, Seq: 5),
                // A wait end round-trips with its own wall-clock time, reason, and waited time.
                new WaitEndEntry(project.BuildId, StatementId: 2, ThreadId: 9, BaseTime.AddMilliseconds(1_137).AddTicks(5), WaitEndReason.Elapsed, WaitedMs: 250, LimitMs: 250, Seq: 6),
            ],
            held: HeldLists.Of(HeldLists.Thread(statementId: 0, threadId: 7, TickAt(11), startSeq: 5, nodeId: 3)));
        RecordDiff(project, tickSeq: 12, 1);
        RecordTrace(
            project,
            tickSeq: 12,
            events: [Hit(project, statementId: 1, "b2")],
            sourceLosses:
            [
                ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.TraceEvent, fromTickSeq: 11, toTickSeq: 12, count: 4, firstSeq: 9),
                ObservationLossEntry.FromSource(project.BuildId, ObservationLossKind.Internal, fromTickSeq: 11, toTickSeq: 12, count: 2),
            ]);

        var recordingDirectory = (await freezeService.FreezeAsync(note: "往復検証", ct))?.RecordingDirectory;
        Assert.NotNull(recordingDirectory);
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);

        var lease = await readService.OpenRecordingAsync(recordingId, ct);
        Assert.NotNull(lease);
        var projectSummary = Assert.Single(Assert.Single(lease.Summary.Runs).Projects);
        Assert.Equal((ProjectStableKey, 11ul, 12ul), (projectSummary.ProjectStableKey, projectSummary.FromTickSeq, projectSummary.ToTickSeq));

        AssertActivityEqual(
            project.FlightRecorder.CaptureActivityTickHistory(11, 12),
            readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 12));
        AssertTraceEqual(
            project.FlightRecorder.CaptureTraceTickHistory(11, 12),
            readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 12));

        // tick T → the Observation Snapshots are equivalent (the tail of the window, the middle, right above the Baseline, outside the window).
        foreach (var tickSeq in new ulong[] { 12, 11, 10 })
        {
            AssertSnapshotEqual(
                project.FlightRecorder.CaptureSnapshot(tickSeq),
                readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, tickSeq));
        }

        Assert.Null(readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 9));
    }

    /// <summary>
    /// A tick that carries only a wait end and no execution (when, under load, the wait end and the next execution are split into different ticks) also gives the same snapshot in an opened Recording as live.
    /// </summary>
    [Fact]
    public async Task OpenRecording_ShouldKeepWaitedOnlyTick_AsLiveCapture()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices();

        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "a1")]);
        RecordTrace(
            project,
            tickSeq: 12,
            events: [new WaitEndEntry(project.BuildId, StatementId: 0, ThreadId: 7, BaseTime.AddMilliseconds(1_200), WaitEndReason.Elapsed, WaitedMs: 300, LimitMs: 300)]);
        RecordDiff(project, tickSeq: 13, 0);
        RecordTrace(project, tickSeq: 13, events: [Hit(project, statementId: 0, "a3")]);

        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        AssertTraceEqual(
            project.FlightRecorder.CaptureTraceTickHistory(11, 13),
            readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 13));
        var waited = readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 12)!.Waited;
        Assert.Equal(12ul, Assert.Contains(0, waited).TickSeq);
    }

    [Fact]
    public async Task OpenRecording_ShouldRestoreExactBaselineTick_WhenTicksAreSparseBeforeWindow()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices(flightRecorderRingTicks: 2);

        // A sparse sequence with a blank between the evicted tick 5 and the window [11,12]. The point of the Baseline must be restored to 5, not to the head of the window - 1 (= 10).
        RecordDiff(project, tickSeq: 5, 0);
        RecordTrace(project, tickSeq: 5, events: [Hit(project, statementId: 0, "a5")]);
        RecordDiff(project, tickSeq: 11, 1);
        RecordDiff(project, tickSeq: 12, 0);

        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        // Boundary: "complete from tick 6 on" matches live (it is known that nothing happened in 6 to 10).
        AssertActivityEqual(
            project.FlightRecorder.CaptureActivityTickHistory(6, 12),
            readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 6, 12));

        // Snapshots in the blank range also answer the same as live (the last execution of stmt0 = 5, the others not executed). Outside the window (T=4), both are null.
        foreach (var tickSeq in new ulong[] { 12, 8, 5 })
        {
            AssertSnapshotEqual(
                project.FlightRecorder.CaptureSnapshot(tickSeq),
                readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, tickSeq));
        }

        Assert.Null(project.FlightRecorder.CaptureSnapshot(4));
        Assert.Null(readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 4));
    }

    // ---- The list, open / close, resolving the Build Snapshot ----

    [Fact]
    public async Task GetRecordings_ShouldListOnlyCompletedRecordings_FromRecordingInfoIndex()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        var recordingDirectory = (await freezeService.FreezeAsync(note: "一覧テスト", ct))?.RecordingDirectory;

        // A folder without the completion marker (recording-info.json) cannot be opened, but it is not silently dropped from the list; it is listed under "unreadable" with the reason.
        store.Written[Path.Combine(Path.GetDirectoryName(recordingDirectory!)!, "incomplete", "runs", "r", "x", "execution-timeline.jsonl")] = "";

        var list = await readService.GetRecordingsAsync(ct);
        Assert.Equal(new UnreadableRecording("incomplete", UnreadableRecordingReason.Unreadable), Assert.Single(list.Unreadable));
        var summary = Assert.Single(list.Recordings);
        Assert.Equal(Path.GetFileName(recordingDirectory!), summary.RecordingId);
        Assert.Equal("一覧テスト", summary.Note);
        Assert.Equal(BaseTime.AddMinutes(10), summary.FrozenAt);
        var run = Assert.Single(summary.Runs);
        Assert.Equal((RunId, 100, RunStartedAt), (run.RunId, run.ProcessId, run.StartedAt));

        // The fake BuildSnapshotStore has not imported it, so the fact that it could not be bundled appears in the copy of the index.
        var summaryProject = Assert.Single(run.Projects);
        Assert.Equal((BuildSnapshotSource.NotAvailable, BuildSnapshotMissingReason.NotBundled), (summaryProject.BuildSnapshot, summaryProject.BuildSnapshotReason));
    }

    /// <summary>An unreadable project is skipped and the Recording itself opens. The fact that it could not be read remains on the project with the reason (a fact about the contents of the Recording; no Notice is issued).</summary>
    [Fact]
    public async Task OpenRecording_ShouldKeepTheProjectWithReason_WhenProjectCannotBeRead()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        var recordingId = Path.GetFileName(recordingDirectory!);
        var traceLogPath = store.Written.Keys.Single(path => path.EndsWith("trace-log.jsonl", StringComparison.Ordinal));
        store.Written.Remove(traceLogPath);

        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        Assert.Null(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));
        var opened = readService.GetRecordingProject(recordingId, RunId, project.BuildId);
        Assert.NotNull(opened);
        Assert.Equal((project.BuildId, RecordingProjectReadStatus.FilesMissing), (opened.BuildId, opened.Status));
        Assert.Null(opened.InstrumentationMap);
    }

    [Fact]
    public async Task OpenAndRelease_ShouldScopeCaptureToTheOpenedRecording()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v")]);
        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);

        // Naming one that is not open, does not exist, or contains a path separator always gives null.
        Assert.Null(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));
        Assert.Null(await readService.OpenRecordingAsync("no-such-recording", ct));
        Assert.Null(await readService.OpenRecordingAsync("../" + recordingId, ct));

        var lease = await readService.OpenRecordingAsync(recordingId, ct);
        Assert.NotNull(lease);
        Assert.NotNull(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));
        Assert.Null(readService.CaptureActivityTickHistory("other-recording", RunId, project.BuildId, 11, 11));
        Assert.Null(readService.CaptureActivityTickHistory(recordingId, Guid.NewGuid(), project.BuildId, 11, 11));

        // The coordinate system is looked up from builds/ on the Recording side (the bundled Map and its folder). A run that does not exist gives null.
        var opened = readService.GetRecordingProject(recordingId, RunId, project.BuildId);
        Assert.NotNull(opened);
        Assert.Equal(project.BuildId, opened.BuildId);
        Assert.Equal(project.BuildId, opened.InstrumentationMap!.BuildId);
        Assert.StartsWith(recordingDirectory!, opened.BuildSnapshotDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Null(readService.GetRecordingProject(recordingId, Guid.NewGuid(), project.BuildId));

        // Returning the lease releases it (because it is the last one). Returning it twice does nothing.
        lease.Dispose();
        lease.Dispose();
        Assert.Null(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));
        Assert.Null(readService.GetRecordingProject(recordingId, RunId, project.BuildId));
    }

    /// <summary>In a Recording without a bundled build, only the facts can be read (the range of recorded statements). For the coordinate system both the Map and the folder are null, and it does not fall back to the current disk.</summary>
    [Fact]
    public async Task GetRecordingProject_ShouldReturnNoCoordinates_WhenBuildSnapshotIsNotBundled()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, _, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        var recordingId = (await freezeService.FreezeAsync(note: null, ct))!.Summary.RecordingId;

        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        var opened = readService.GetRecordingProject(recordingId, RunId, project.BuildId);
        Assert.NotNull(opened);
        Assert.Equal((project.BuildId, null, null), (opened.BuildId, opened.InstrumentationMap, opened.BuildSnapshotDirectory));
        Assert.NotNull(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));
    }

    /// <summary>The copy of the index in the Freeze response matches what the list returns for the same Recording (a reader can open it directly with the id in the response).</summary>
    [Fact]
    public async Task Freeze_ShouldReturnTheSameSummary_AsTheRecordingList()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, _, project) = CreateServices();
        RecordDiff(project, tickSeq: 11, 0);
        RecordDiff(project, tickSeq: 12, 1);

        var frozen = await freezeService.FreezeAsync(note: "応答の写し", ct);

        Assert.NotNull(frozen);
        var listed = Assert.Single((await readService.GetRecordingsAsync(ct)).Recordings);
        Assert.Equal((listed.RecordingId, listed.FrozenAt, listed.Note), (frozen.Summary.RecordingId, frozen.Summary.FrozenAt, frozen.Summary.Note));
        Assert.Equal(Path.GetFileName(frozen.RecordingDirectory), frozen.Summary.RecordingId);
        var frozenProject = Assert.Single(Assert.Single(frozen.Summary.Runs).Projects);
        var listedProject = Assert.Single(Assert.Single(listed.Runs).Projects);
        Assert.Equal(listedProject, frozenProject);
        Assert.Equal((ProjectStableKey, 11ul, 12ul), (frozenProject.ProjectStableKey, frozenProject.FromTickSeq, frozenProject.ToTickSeq));
    }

    private static void AssertActivityEqual(ActivityTickHistory expected, ActivityTickHistory? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.RetainedFromTickSeq, actual.RetainedFromTickSeq);
        Assert.Equal(expected.LatestObservedTickSeq, actual.LatestObservedTickSeq);
        Assert.Equal(expected.Diffs.Count, actual.Diffs.Count);
        for (var i = 0; i < expected.Diffs.Count; i++)
        {
            AssertDiffEqual(expected.Diffs[i], actual.Diffs[i]);
        }
    }
}
