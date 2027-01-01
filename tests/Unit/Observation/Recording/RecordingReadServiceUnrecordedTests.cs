using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Tests.Fixtures;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingReadServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Losses are not silent in a Recording either: the marks of the run are copied to the index, and projects and lines that could not be read remain with the reason.</summary>
public sealed class RecordingReadServiceUnrecordedTests
{
    /// <summary>The marks of the run (observations that could not be put into the record) are copied to the index of the Recording at Freeze, and can also be read from the run of an opened Recording (losses are not silent in a Recording either).</summary>
    [Fact]
    public async Task Freeze_ShouldCarryTheRunUnrecorded_IntoTheRecordingIndex()
    {
        var ct = TestContext.Current.CancellationToken;
        var mark = new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, Guid.Parse("eeeeeeee-0000-4000-8000-000000000009"), null, 11);
        var (freezeService, readService, _, project) = CreateServices(configureProcess: process => process.TryAddUnrecorded(mark));
        RecordDiff(project, tickSeq: 11, 0);

        var frozen = await freezeService.FreezeAsync(note: null, ct);

        Assert.NotNull(frozen);
        var listed = Assert.Single((await readService.GetRecordingsAsync(ct)).Recordings);
        Assert.Equal([mark], Assert.Single(listed.Runs).Unrecorded);
    }

    /// <summary>A WaitPoint held since before the range is "held" for the whole period in an opened Recording too (it is not lost by replaying from empty).</summary>
    [Fact]
    public async Task OpenRecording_ShouldRestoreHeld_WhenTheWaitBeganBeforeTheRange()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices(flightRecorderRingTicks: 2);
        RecordDiff(project, tickSeq: 10, 0);
        RecordTrace(project, tickSeq: 10, held: HeldLists.Of(HeldLists.Thread(statementId: 1, threadId: 7, TickAt(10))));
        RecordDiff(project, tickSeq: 11, 0);
        RecordDiff(project, tickSeq: 12, 0);

        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        foreach (var tickSeq in new ulong[] { 11, 12 })
        {
            Assert.Equal([1], readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, tickSeq)!.Held.Keys);
        }
    }

    /// <summary>A record that started midway (this debugger did not receive anything before its first tick) does not claim to be "complete from the start" even when made into a Recording.</summary>
    [Fact]
    public async Task OpenRecording_ShouldKeepTheBoundary_OfARecordStartedMidway()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices();
        project.FlightRecorder.MarkStartsAt(40);
        RecordDiff(project, tickSeq: 40, 0);
        RecordDiff(project, tickSeq: 41, 1);

        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        Assert.Equal(40ul, readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 1, 41)!.RetainedFromTickSeq);
        Assert.Null(readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 10));
    }

    /// <summary>The current set can be read in a Recording too: the state at the start says the set from before the range, and a set switched to inside the range applies from that tick.</summary>
    [Fact]
    public async Task OpenRecording_ShouldRestoreTheCurrentSet_AtTheStartAndAtTheSwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices(flightRecorderRingTicks: 2);
        RecordDiff(project, tickSeq: 10, 0);
        project.RecordTraceTick(10, TickAt(10), [], [], held: null, new ObservationSetRef("default", "default"));
        RecordDiff(project, tickSeq: 11, 0);
        RecordDiff(project, tickSeq: 12, 0);
        project.RecordTraceTick(12, TickAt(12), [], [], held: null, new ObservationSetRef("checkout", "Checkout"));

        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        Assert.NotNull(await readService.OpenRecordingAsync(recordingId, ct));

        // The range is [11,12]. The state at the start says the set from before, and there is one currentSet line at the tick of the switch
        var traceLog = store.Written.Single(file => file.Key.EndsWith("trace-log.jsonl", StringComparison.Ordinal)).Value;
        var lines = JsonLines.Parse(traceLog);
        Assert.Equal("default", lines[0].GetProperty("atStart").GetProperty("currentSet").GetProperty("setId").GetString());
        var line = Assert.Single(lines, line => line.TryGetProperty("type", out var type) && type.GetString() == "currentSet");
        Assert.Equal(
            (12ul, "checkout", "Checkout", TickAt(12)),
            (line.GetProperty("tick").GetUInt64(), line.GetProperty("setId").GetString(), line.GetProperty("name").GetString(), line.GetProperty("at").GetDateTimeOffset()));

        Assert.Equal("default", readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 11)!.CurrentSet?.SetId);
        Assert.Equal(new ObservationSetRef("checkout", "Checkout"), readService.CaptureObservationSnapshot(recordingId, RunId, project.BuildId, 12)!.CurrentSet);
    }
}
