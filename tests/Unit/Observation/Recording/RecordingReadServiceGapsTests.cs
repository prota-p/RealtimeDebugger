using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingEquivalenceAssert;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingReadServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>A Recording with ranges (gaps) where Layer 2 discarded records by its own limit: the state at the start holds the latest values of the discarded records, and "unknown" appears only inside the range.</summary>
public sealed class RecordingReadServiceGapsTests
{
    [Fact]
    [Trait("Spec", "Spec.Recording.LossIsNotAbsence")]
    public async Task OpenRecording_ShouldRestoreValuesFoldedAtTheGap_AndSayUnknownOnlyInsideIt()
    {
        var ct = TestContext.Current.CancellationToken;

        // Sets the memory limit of Layer 2 to "one record", and makes a Recording where the records of ticks 11 and 12 were evicted inside the window.
        var probe = CreateServices();
        RecordTrace(probe.Project, tickSeq: 1, events: [Hit(probe.Project, statementId: 0, "x")]);
        var oneRecordBytes = probe.Project.FlightRecorder.TraceBytes;

        var (freezeService, readService, store, project) = CreateServices(traceMemoryLimitBytes: oneRecordBytes);
        RecordDiff(project, tickSeq: 11, 0);
        RecordTrace(project, tickSeq: 11, events: [Hit(project, statementId: 0, "v")]);
        RecordDiff(project, tickSeq: 12, 0, 1);
        RecordTrace(project, tickSeq: 12, events: [Hit(project, statementId: 0, "v")]);
        RecordDiff(project, tickSeq: 13, 0);
        RecordTrace(project, tickSeq: 13, events: [Hit(project, statementId: 0, "v")]);

        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        // gaps [11,12] → only records from 13 on. The discarded 11 and 12 are folded into the state at the start (as of tick 12) and written to atStart.
        AssertTraceEqual(
            project.FlightRecorder.CaptureTraceTickHistory(11, 13),
            readService.CaptureTraceTickHistory(recordingId, RunId, project.BuildId, 11, 13));
        foreach (var tickSeq in new ulong[] { 11, 12, 13 })
        {
            AssertSnapshotEqual(
                project.FlightRecorder.CaptureSnapshot(tickSeq),
                readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, tickSeq));
        }

        // A T past the range (12 or later) has no loss. stmt1 (an execution without a Tracepoint) is "absent", not "unknown".
        var after = readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 13)!;
        Assert.Null(after.TraceUnknownRange);
        Assert.NotEqual(LatestTraceStatus.Unknown, after.LatestTraceStatusOf(1));
        Assert.Null(after.LatestTraceOf(1));
        Assert.NotEqual(LatestTraceStatus.Unknown, after.LatestTraceStatusOf(0));

        // Inside the range (T = 11), the hit at tick 11 cannot be folded (the state at the start is as of tick 12, so it would be a value from the future).
        var inside = readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 11)!;
        Assert.Equal(new TickSeqRange(1, 11), inside.TraceUnknownRange);
        Assert.Equal(LatestTraceStatus.Unknown, inside.LatestTraceStatusOf(0));
        Assert.Null(inside.LatestTraceOf(0));
    }
}
