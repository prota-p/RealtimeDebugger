using RealtimeDebugger.Tests.Fixtures.Observation;

using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Screenshots.ScreenshotCaptureWorkerHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>Following the `longEdge` of the intent (the size of the captured screen).</summary>
public sealed class ScreenshotCaptureWorkerLongEdgeTests : IDisposable
{
    private readonly ScreenshotCaptureWorkerHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    /// <summary>The `longEdge` of the intent is passed as is to the capture options. If omitted, it is the default (1280). If it changes while running, the interval is closed and reopened with the new size.</summary>
    [Fact]
    public void LongEdgeOfTheIntent_ShouldReachTheCapturer_AndReopenWhenItChanges()
    {
        var registry = ScreenshotTestData.ProcessIntent();
        var worker = _harness.CreateWorker(registry);
        _harness.RegisterRun();
        worker.RunOnce();
        Assert.Equal(1280, _harness.Capturer.LastOptions!.LongEdgePixels);

        _harness.AdvanceTickTo(worker, 5);
        Replace(worker, registry, ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process, LongEdge: 640)));
        worker.RunOnce();

        Assert.Equal(new ScreenshotEncodingOptions(640, 160, 75), _harness.Capturer.LastOptions);
        Assert.Equal(2, _harness.Capturer.OpenCount);
        var coverage = _harness.ReadLines().Where(IsCoverage).ToList();
        Assert.Equal(3, coverage.Count);
        Assert.Contains("\"state\":\"stopped\"", coverage[1]);
        Assert.Contains("\"state\":\"started\"", coverage[2]);
    }

    /// <summary>An inconsistency in size is treated the same as an inconsistency in the target (all are Invalid and nothing is captured). An omitted one and one that writes the default value are the same.</summary>
    [Fact]
    public void EntriesForProjectsOfTheSameRun_ShouldAllBeInvalid_WhenTheLongEdgesDisagree()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process),
            new ScreenshotEntry(OtherProjectKey, ScreenshotTargetKind.Process, LongEdge: 640))));
        _harness.RegisterRun(OtherProjectKey);
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker).State);
        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker, OtherProjectKey).State);
        Assert.Equal(0, _harness.Capturer.OpenCount);
    }

    [Fact]
    public void EntriesForProjectsOfTheSameRun_ShouldAllBeBound_WhenOneOmitsTheLongEdgeAndTheOtherWritesTheDefault()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process),
            new ScreenshotEntry(OtherProjectKey, ScreenshotTargetKind.Process, LongEdge: 1280))));
        _harness.RegisterRun(OtherProjectKey);
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);
        Assert.Equal(1, _harness.Capturer.OpenCount);
    }
}
