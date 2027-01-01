using RealtimeDebugger.Observation.Public.Recording;
using static RealtimeDebugger.Tests.Unit.Observation.Recording.RecordingReadServiceHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Recording;

/// <summary>Leases of opened Recordings: the same id shares the load, which is kept by the number of leases and released at 0. The number of loaded Recordings has a limit, and the number and the limit can be read as state (Usage).</summary>
public sealed class RecordingReadServiceLeasesTests
{
    /// <summary>Even if two people open the same Recording, the load is shared, and it is not released until the last lease is returned.</summary>
    [Fact]
    public async Task OpenTwice_ShouldShareTheLoadedRecording_UntilTheLastLeaseIsReturned()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices(openedRecordingLimit: 1);
        RecordDiff(project, tickSeq: 11, 0);
        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);

        var first = await readService.OpenRecordingAsync(recordingId, ct);
        // Even with a limit of 1, the second open of the same id is not counted (the count is of loaded Recordings).
        var second = await readService.OpenRecordingAsync(recordingId, ct);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(first.Summary.RecordingId, second.Summary.RecordingId);

        first.Dispose();
        Assert.NotNull(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));

        second.Dispose();
        Assert.Null(readService.CaptureActivityTickHistory(recordingId, RunId, project.BuildId, 11, 11));
    }

    /// <summary>A Recording cannot be opened when the number of loaded ones has reached the limit. The number and the limit can be read as state (Usage), and a notification is raised at each load and release (when the open fails because of the limit, the state does not change, so there is no notification).</summary>
    [Fact]
    public async Task Open_ShouldFail_WhenTheLimitIsReached_AndUsageShouldFollowLoadsAndReleases()
    {
        var ct = TestContext.Current.CancellationToken;
        var (freezeService, readService, store, project) = CreateServices(openedRecordingLimit: 1);
        RecordDiff(project, tickSeq: 11, 0);
        var recordingDirectory = (await freezeService.FreezeAsync(note: null, ct))?.RecordingDirectory;
        BundleMap(store, recordingDirectory!, project.InstrumentationMap!);
        var recordingId = Path.GetFileName(recordingDirectory!);
        var changes = new List<OpenedRecordingUsage>();
        readService.UsageChanged += changes.Add;
        Assert.Equal(new OpenedRecordingUsage(0, 1), readService.Usage);

        var lease = await readService.OpenRecordingAsync(recordingId, ct);
        Assert.NotNull(lease);
        Assert.Equal(new OpenedRecordingUsage(1, 1), readService.Usage);

        // Limit: another id cannot be opened (this id itself is shared, so it can be opened). The state does not change, and no Notice is issued.
        Assert.Null(await readService.OpenRecordingAsync("another-recording", ct));

        lease.Dispose();
        Assert.Equal(new OpenedRecordingUsage(0, 1), readService.Usage);
        Assert.Equal([new OpenedRecordingUsage(1, 1), new OpenedRecordingUsage(0, 1)], changes);
    }
}
