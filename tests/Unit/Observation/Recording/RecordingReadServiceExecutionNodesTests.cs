using RealtimeDebugger.Observation.Application.Recording;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.Recording;
using RealtimeDebugger.Tests.Fixtures.Observation;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingEquivalenceAssert;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingReadServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>A Recording with Execution Nodes: the nodes needed to trace all the parents from the hits in the range remain in `execution-nodes.jsonl` of the run, and in an opened Recording too the parents can be traced from the node number of a hit.</summary>
public sealed class RecordingReadServiceExecutionNodesTests
{
    private const string ExecutionNodesFileName = "execution-nodes.jsonl";

    private static ExecutionNodeEntry Node(ObservedProject project, long nodeId, long parentNodeId, int entryStatementId = 0)
        => new(project.BuildId, nodeId, parentNodeId, entryStatementId, ThreadId: 7);

    private async Task<string> FreezeAndOpenAsync(
        FlightRecorderFreezeService freezeService,
        RecordingReadService readService,
        FakeRecordingStore store,
        ObservedProject project,
        Action<string>? editRecording = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        editRecording?.Invoke(recordingDirectory!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));
        return recordingId;
    }

    private static string ExecutionNodesPath(FakeRecordingStore store)
        => Assert.Single(store.Written.Keys, path => path.EndsWith(ExecutionNodesFileName, StringComparison.Ordinal));

    [Fact]
    public async Task OpenRecording_ShouldRestoreTheNodesReachableFromHits_AndTheNodeEachHitPointsAt()
    {
        ObservedProcess? process = null;
        var (freezeService, readService, store, project) = CreateServices(configureProcess: created => process = created);

        // The table has 4 nodes. The hits in the range point only to 6, so 6 and its parent 5 remain (no hit points to 8; there is no hit pointing to 7)
        process!.ExecutionNodes.Record(
            [Node(project, 5, 0), Node(project, 6, 5, entryStatementId: 1), Node(project, 7, 6), Node(project, 8, 0)], tickSeq: 11, capacity: 100);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v") with { ExecutionNodeId = 6 }, Hit(project, statementId: 0, "w")]);
        RecordDiff(project, tickSeq: 12, 0);

        var recordingId = await FreezeAndOpenAsync(freezeService, readService, store, project);

        // There is one node file directly under the run (outside the project folders)
        var path = ExecutionNodesPath(store);
        Assert.EndsWith(Path.Combine("runs", SessionFileLayout.BuildRunDirectoryName(RunStartedAt, RunId), ExecutionNodesFileName), path);

        var opened = readService.GetExecutionNodes(recordingId, RunId);
        Assert.NotNull(opened);
        Assert.Equal([Node(project, 5, 0), Node(project, 6, 5, entryStatementId: 1)], opened.CollectWithAncestors([6]));
        Assert.Equal(2, opened.Count);

        // The hit comes back with its node number (also as the Latest Recorded Value)
        AssertTraceEqual(project.FlightRecorder.CaptureTraceTickHistory(11, 12), readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 12));
        AssertSnapshotEqual(
            project.FlightRecorder.CaptureSnapshot(12),
            readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 12));

        // The trace-log of the project has no node lines
        var traceLog = Assert.Single(store.Written, file => file.Key.EndsWith("trace-log.jsonl", StringComparison.Ordinal)).Value;
        Assert.DoesNotContain("\"type\":\"node\"", traceLog);
        Assert.DoesNotContain("nodesFromTick", traceLog);
    }

    [Fact]
    public async Task Freeze_ShouldNotWriteTheNodeFile_WhenNoHitPointsAtANode()
    {
        ObservedProcess? process = null;
        var (freezeService, readService, store, project) = CreateServices(configureProcess: created => process = created);
        process!.ExecutionNodes.Record([Node(project, 5, 0)], tickSeq: 11, capacity: 100);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v")]);

        var recordingId = await FreezeAndOpenAsync(freezeService, readService, store, project);

        Assert.DoesNotContain(store.Written.Keys, path => path.EndsWith(ExecutionNodesFileName, StringComparison.Ordinal));
        Assert.Equal(0, readService.GetExecutionNodes(recordingId, RunId)!.Count);

        // No file means "there was no record of nodes", not that it could not be read
        var run = readService.GetRecordingRun(recordingId, RunId);
        Assert.Equal((RecordingExecutionNodesReadStatus.NotRecorded, 0, false), (run?.ExecutionNodesStatus, run?.ExecutionNodesUnreadableLines, run?.HasExecutionNodesGap));
        Assert.Null(readService.GetRecordingRun(recordingId, Guid.NewGuid()));
    }

    [Fact]
    [Trait("Spec", "Spec.Recording.LossIsNotAbsence")]
    public async Task OpenRecording_ShouldKeepTheHitsNodeId_WhenTheNodeWasDroppedFromTheTable()
    {
        ObservedProcess? process = null;
        var (freezeService, readService, store, project) = CreateServices(configureProcess: created => process = created);

        // Node 2 is not in the table (discarded by the limit). The hit keeps the node number, and tracing from node 3 ends where its parent (2) is not in the table
        process!.ExecutionNodes.Record([Node(project, 3, 2)], tickSeq: 12, capacity: 100);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v") with { ExecutionNodeId = 2 }]);
        RecordDiff(project, tickSeq: 12, 0);
        RecordTrace(project, tickSeq: 12, events: [Hit(project, statementId: 0, "w") with { ExecutionNodeId = 3 }]);

        var recordingId = await FreezeAndOpenAsync(freezeService, readService, store, project);

        var opened = readService.GetExecutionNodes(recordingId, RunId)!;
        Assert.Equal([Node(project, 3, 2)], opened.CollectWithAncestors([2, 3]));
        var records = readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 12)!.Records;
        Assert.Equal([2L, 3L], records.Select(record => record.Hits()[0].ExecutionNodeId));
    }

    [Theory]
    [InlineData(false, 2, RecordingExecutionNodesReadStatus.Restored, 2)] // even if unreadable lines are mixed in, the nodes that were read are used (the unreadable lines are counted)
    [InlineData(true, 0, RecordingExecutionNodesReadStatus.OtherRun, 0)] // the node file of another run (it was replaced) is not used
    [Trait("Spec", "Spec.Recording.LossIsNotAbsence")]
    public async Task OpenRecording_ShouldSkipUnreadableNodeLines_AndIgnoreTheFileOfAnotherRun_AndReportIt(
        bool isOfAnotherRun, int expectedNodeCount, RecordingExecutionNodesReadStatus expectedStatus, int expectedUnreadableLines)
    {
        ObservedProcess? process = null;
        var (freezeService, readService, store, project) = CreateServices(configureProcess: created => process = created);
        process!.ExecutionNodes.Record([Node(project, 5, 0), Node(project, 6, 5)], tickSeq: 11, capacity: 100);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v") with { ExecutionNodeId = 6 }]);

        var recordingId = await FreezeAndOpenAsync(
            freezeService, readService, store, project,
            editRecording: _ =>
            {
                var path = ExecutionNodesPath(store);
                store.Written[path] = isOfAnotherRun
                    ? store.Written[path].Replace(RunId.ToString(), "9d9d9d9d-0000-4000-8000-000000000009", StringComparison.Ordinal)
                    : store.Written[path] + "not json\n{\"type\":\"node\",\"node\":0}\n";
            });

        // In both cases the Recording can be opened and the hit has the node number (only whether the parents can be traced differs)
        Assert.Equal(expectedNodeCount, readService.GetExecutionNodes(recordingId, RunId)!.Count);
        Assert.Equal(6, readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 11)!.Records[0].Hits()[0].ExecutionNodeId);

        // What could not be read is held in the report, not silently turned into an empty table
        var run = readService.GetRecordingRun(recordingId, RunId);
        Assert.Equal((expectedStatus, expectedUnreadableLines, true), (run?.ExecutionNodesStatus, run?.ExecutionNodesUnreadableLines, run?.HasExecutionNodesGap));
    }

    /// <summary>When the node file is larger than the limit or cannot be read as lines, the table is empty and the report holds the reason. The hits can be read.</summary>
    [Theory]
    [InlineData(true, RecordingExecutionNodesReadStatus.TooLarge)]
    [InlineData(false, RecordingExecutionNodesReadStatus.OtherRun)] // a file whose first line (which states the run) cannot be read cannot be confirmed to belong to this run
    public async Task OpenRecording_ShouldReportWhyTheNodeFileWasNotRead(bool isTooLarge, RecordingExecutionNodesReadStatus expectedStatus)
    {
        ObservedProcess? process = null;
        var (freezeService, readService, store, project) = CreateServices(configureProcess: created => process = created);
        process!.ExecutionNodes.Record([Node(project, 5, 0)], tickSeq: 11, capacity: 100);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v") with { ExecutionNodeId = 5 }]);

        var recordingId = await FreezeAndOpenAsync(
            freezeService, readService, store, project,
            editRecording: _ =>
            {
                if (isTooLarge)
                {
                    store.TooLargeFiles.Add(ExecutionNodesPath(store));
                }
                else
                {
                    store.Written[ExecutionNodesPath(store)] = "not json\n";
                }
            });

        Assert.Equal(0, readService.GetExecutionNodes(recordingId, RunId)!.Count);
        Assert.Equal(expectedStatus, readService.GetRecordingRun(recordingId, RunId)?.ExecutionNodesStatus);
        Assert.Equal(5, readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 11)!.Records[0].Hits()[0].ExecutionNodeId);
    }

    /// <summary>The report of the loaded Recordings (the source of the Control API entrance) lists the runs and projects in the index together with whether they were read. Once closed, a Recording is not listed.</summary>
    [Fact]
    public async Task ListOpenedReadReports_ShouldListRunsAndProjects_WithWhatWasNotRead()
    {
        ObservedProcess? process = null;
        var (freezeService, readService, store, project) = CreateServices(configureProcess: created => process = created);
        process!.ExecutionNodes.Record([Node(project, 5, 0)], tickSeq: 11, capacity: 100);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v") with { ExecutionNodeId = 5 }]);
        Assert.Empty(readService.ListOpenedReadReports());

        var recordingId = await FreezeAndOpenAsync(
            freezeService, readService, store, project,
            editRecording: _ => store.Written[ExecutionNodesPath(store)] += "not json\n");

        var recording = Assert.Single(readService.ListOpenedReadReports());
        Assert.Equal(recordingId, recording.RecordingId);
        var run = Assert.Single(recording.Runs);
        Assert.Equal(new OpenedRecordingRun(RunId, RecordingExecutionNodesReadStatus.Restored, 1), run.Run);
        var reported = Assert.Single(run.Projects);
        Assert.Equal((project.BuildId, RecordingProjectReadStatus.Restored, RecordingMapState.Bundled, 0), (reported.BuildId, reported.Status, reported.MapState, reported.UnreadableLines));
    }
}
