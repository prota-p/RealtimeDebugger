using RealtimeDebugger.Tests.Fixtures.Observation;
using Microsoft.Extensions.Logging.Abstractions;

using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Screenshots.ScreenshotCaptureWorkerHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>
/// What the capture worker keeps to on the "accumulating" side. The capture itself (WGC) is pinned by the real-device tests (tests/Platforms/Windows), so
/// these tests use a fake port and look only at how ticks are attached, the boundaries of intervals, eviction, compaction, and following the intent (`Screenshot` entry).
/// No thread is started; <see cref="ScreenshotCaptureWorker.RunOnce"/> is called directly to advance one cycle at a time (without waiting for real time).
/// </summary>
public sealed class ScreenshotCaptureWorkerTests : IDisposable
{
    private readonly ScreenshotCaptureWorkerHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    [Fact]
    public void ChangedScreen_ShouldWriteFrameKeyedByLatestTick_AndSkipUnchangedCycles()
    {
        var worker = _harness.CreateWorker();
        _harness.RegisterRun();

        // Resolving the window (first cycle): no image yet
        worker.RunOnce();
        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);

        _harness.AdvanceTickTo(worker, 100);
        _harness.Capturer.Capture(ProcessId).Enqueue();
        worker.RunOnce();

        // A cycle without changes adds no line (the coverage interval expresses "it was watched but did not change")
        worker.RunOnce();
        worker.RunOnce();

        var frames = _harness.ReadLines().Where(IsFrame).ToList();
        Assert.Single(frames);
        Assert.Contains("\"tick\":100", frames[0]);
        Assert.Contains("tick-00000100.jpg", frames[0]);
        Assert.True(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000100.jpg")));
    }

    [Fact]
    public void SecondImageInSameTick_ShouldOverwriteTheFrame()
    {
        var worker = _harness.CreateWorker();
        _harness.RegisterRun();
        worker.RunOnce();

        // Returns 2 images without advancing the tick = overwritten with "the last screen seen during tick T"
        _harness.AdvanceTickTo(worker, 7);
        _harness.Capturer.Capture(ProcessId).Enqueue(jpegBytes: 16).Enqueue(jpegBytes: 64);
        worker.RunOnce();
        worker.RunOnce();

        var frames = _harness.ReadLines().Where(IsFrame).ToList();
        Assert.Single(frames);
        Assert.Contains("\"bytes\":68", frames[0]);
        Assert.Equal(68, new FileInfo(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000007.jpg")).Length + 4);
    }

    [Fact]
    public void UnresolvableWindow_ShouldStayUnbound_AndNotWriteCoverageStarted()
    {
        _harness.Capturer.UnresolvableProcessIds.Add(ProcessId);
        var worker = _harness.CreateWorker();
        _harness.RegisterRun();

        worker.RunOnce();
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Unbound, _harness.CoverageOf(worker).State);
        Assert.DoesNotContain(_harness.ReadLines(), line => line.Contains("\"state\":\"started\"", StringComparison.Ordinal));
    }

    [Fact]
    public void MinimizedTarget_ShouldCloseTheCoverageInterval_AndReopenOnRestore()
    {
        var worker = _harness.CreateWorker();
        _harness.RegisterRun();
        worker.RunOnce();

        _harness.AdvanceTickTo(worker, 10);
        _harness.Capturer.Capture(ProcessId).State = ScreenshotCaptureState.TargetHidden;
        worker.RunOnce();
        Assert.Equal(ScreenshotCoverageState.Minimized, _harness.CoverageOf(worker).State);

        _harness.AdvanceTickTo(worker, 20);
        _harness.Capturer.Capture(ProcessId).State = ScreenshotCaptureState.Capturing;
        worker.RunOnce();

        var coverage = _harness.ReadLines().Where(IsCoverage).ToList();
        Assert.Equal(3, coverage.Count);
        Assert.Contains("\"state\":\"started\"", coverage[0]);
        Assert.Contains("\"reason\":\"minimized\"", coverage[1]);
        Assert.Contains("\"state\":\"started\"", coverage[2]);
    }

    [Fact]
    public void RunThatDisappears_ShouldCloseTheIntervalSoAsOfHasAnUpperBound()
    {
        var worker = _harness.CreateWorker();
        var process = _harness.RegisterRun();
        worker.RunOnce();

        _harness.AdvanceTickTo(worker, 42);
        _harness.Capturer.Capture(ProcessId).Enqueue();
        worker.RunOnce();

        _harness.Processes.Unregister(process.WebSocketClientId);
        worker.RunOnce();

        Assert.True(_harness.Capturer.Capture(ProcessId).Disposed);
        Assert.Empty(worker.Coverage);
        var last = _harness.ReadLines().Last(IsCoverage);
        Assert.Contains("\"state\":\"stopped\"", last);
        Assert.Contains("\"reason\":\"run-ended\"", last);
    }

    [Fact]
    public void StorageLimit_ShouldEvictOldestImages_AndCompactTheIndex()
    {
        // 1 image = jpeg 64 + thumbnail 4 = 68 bytes. With a limit of 200 bytes, the first image is dropped at the third
        var worker = _harness.CreateWorker(storageLimitBytes: 200);
        _harness.RegisterRun();
        worker.RunOnce();

        for (var tick = 1UL; tick <= 40; tick++)
        {
            _harness.AdvanceTickTo(worker, tick);
            _harness.Capturer.Capture(ProcessId).Enqueue(jpegBytes: 64);
            worker.RunOnce();
        }

        Assert.False(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000001.jpg")));
        Assert.True(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000040.jpg")));

        // Compaction does not run at every eviction (to keep appends O(1)), so in the meantime "the line exists but the image does not" remains.
        // This is the contract for readers defined by configuration-persistence.md「観測事実の run 次元」
        Assert.True(_harness.ReadLines().Count(IsFrame) < 40, "compaction should have dropped dead rows");

        // It cleans up when stopping, so after closing every line points to a live image
        worker.CloseAll(CoverageStopReason.DebuggerStopped);
        Assert.All(_harness.ReadLines().Where(IsFrame), line =>
        {
            Assert.True(ScreenshotIndexFormatter.ParseRow(line).TryGetValue(out var row));
            var frame = Assert.IsType<ScreenshotFrameRow>(row);
            Assert.True(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, frame.FileName)), frame.FileName);
        });
        Assert.False(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, SessionFileLayout.ScreenshotIndexFileName + ".tmp")));
    }

    [Fact]
    public void TickWindow_ShouldEvictFramesOlderThanTheRing()
    {
        var worker = _harness.CreateWorker(ringTicks: 5);
        _harness.RegisterRun();
        worker.RunOnce();

        foreach (var tick in new ulong[] { 1, 2, 10 })
        {
            _harness.AdvanceTickTo(worker, tick);
            _harness.Capturer.Capture(ProcessId).Enqueue();
            worker.RunOnce();
        }

        // Those outside the window of 5 ticks back from the latest tick 10 (1 and 2) are dropped
        Assert.False(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000001.jpg")));
        Assert.False(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000002.jpg")));
        Assert.True(File.Exists(Path.Combine(_harness.ScreenshotsDirectory, "tick-00000010.jpg")));
    }

    [Fact]
    public void NoScreenshotIntent_ShouldNotTouchTheFileSystem()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(AcceptedObservationConfiguration.Empty));
        _harness.RegisterRun();

        worker.RunOnce();
        worker.RunOnce();

        // The window of a run without an intent is not resolved (the port is not called = neither a capture nor a folder is created)
        Assert.Equal(0, _harness.Capturer.OpenCount);
        Assert.Empty(worker.Coverage);
        Assert.False(Directory.Exists(_harness.ScreenshotsDirectory));
    }

    [Fact]
    public void PortNotRegistered_ShouldNotBegin()
    {
        var worker = new ScreenshotCaptureWorker(
            NullLogger<ScreenshotCaptureWorker>.Instance,
            new DebuggerHostOptions { RtdRootPath = _harness.RootPath },
            _harness.Processes,
            ScreenshotTestData.ProcessIntent(),
            new FileScreenshotStore(),
            _harness.TimeProvider,
            capturer: null);

        Assert.False(worker.TryBegin());
    }

    [Fact]
    public void RemovingTheIntent_ShouldStopCaptureWithDisabled_AndKeepThePastReadable()
    {
        var registry = ScreenshotTestData.ProcessIntent();
        var worker = _harness.CreateWorker(registry);
        _harness.RegisterRun();
        worker.RunOnce();

        _harness.AdvanceTickTo(worker, 12);
        _harness.Capturer.Capture(ProcessId).Enqueue();
        worker.RunOnce();

        // Removing the intent = the worker closes the interval in the next cycle (the lines and images remain = the past can be read as-of)
        Replace(worker, registry, AcceptedObservationConfiguration.Empty);
        _harness.AdvanceTickTo(worker, 13);
        worker.RunOnce();

        Assert.True(_harness.Capturer.Capture(ProcessId).Disposed);
        Assert.Empty(worker.Coverage);
        var last = _harness.ReadLines().Last(IsCoverage);
        Assert.Contains("\"state\":\"stopped\"", last);
        Assert.Contains("\"reason\":\"disabled\"", last);
        Assert.Contains(_harness.ReadLines(), IsFrame);
    }

    [Fact]
    public void ChangingTheTarget_ShouldCloseTheIntervalAndReopenOnTheNewTarget()
    {
        var registry = ScreenshotTestData.ProcessIntent();
        var worker = _harness.CreateWorker(registry);
        _harness.RegisterRun();
        worker.RunOnce();

        _harness.AdvanceTickTo(worker, 5);
        Replace(worker, registry, ObservationConfigurationTestData.Screenshots(ObservationConfigurationTestData.WindowScreenshot(ProjectKey, "Terminal")));
        worker.RunOnce();

        var coverage = _harness.ReadLines().Where(IsCoverage).ToList();
        Assert.Equal(3, coverage.Count);
        Assert.Contains("\"target\":\"process\"", coverage[0]);
        Assert.Contains("\"state\":\"stopped\"", coverage[1]);
        Assert.Contains("\"target\":\"window\"", coverage[2]);
        Assert.Contains("\"state\":\"started\"", coverage[2]);
    }

    /// <summary>In a run whose pid cannot be read (WebAssembly), a process target cannot be captured. Instead of silently not capturing, the intent becomes Invalid.</summary>
    [Fact]
    public void ProcessTarget_ShouldBeInvalid_WhenTheRunHasNoProcessId()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.ProcessIntent());
        _harness.RegisterRun(processId: null);
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker).State);
        Assert.Equal(0, _harness.Capturer.OpenCount);
    }

    [Fact]
    public void EntriesForProjectsOfTheSameRun_ShouldAllBeBound_WhenTheTargetMatches()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process),
            new ScreenshotEntry(OtherProjectKey, ScreenshotTargetKind.Process))));
        _harness.RegisterRun(OtherProjectKey);
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);
        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker, OtherProjectKey).State);

        // There is one capture per run
        Assert.Equal(1, _harness.Capturer.OpenCount);
    }

    [Fact]
    public void EntriesForProjectsOfTheSameRun_ShouldAllBeInvalid_WhenTheTargetsDisagree()
    {
        // If the first one won, the order of the project Keys would decide the capture target, and just adding an intent would silently stop the capture of another intent.
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Desktop),
            new ScreenshotEntry(OtherProjectKey, ScreenshotTargetKind.Process))));
        _harness.RegisterRun(OtherProjectKey);
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker, OtherProjectKey).State);
        Assert.Equal(ScreenshotCoverageState.Invalid, _harness.CoverageOf(worker).State);
        Assert.Equal(0, _harness.Capturer.OpenCount);
    }

    /// <summary>`Screenshot` is permanent and outside the Observation Sets, and is captured whichever set is current.</summary>
    [Fact]
    public void Intent_ShouldBeCaptured_WhicheverSetIsCurrent()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(AcceptedObservationConfiguration.FromSets(
            [ObservationConfigurationTestData.Set("order-flow")],
            "order-flow",
            [new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process)])));
        _harness.RegisterRun();
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);
        Assert.Equal(1, _harness.Capturer.OpenCount);
    }

    [Fact]
    public void EntriesForProjectsOutsideTheRun_ShouldNotTakePart()
    {
        var worker = _harness.CreateWorker(ScreenshotTestData.Registry(ObservationConfigurationTestData.Screenshots(
            new ScreenshotEntry(ProjectKey, ScreenshotTargetKind.Process),
            new ScreenshotEntry("tests/debuggees/NotInThisRun", ScreenshotTargetKind.Desktop))));
        _harness.RegisterRun();
        worker.RunOnce();

        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);
        Assert.DoesNotContain(worker.Coverage.Keys, key => key.ProjectStableKey == "tests/debuggees/NotInThisRun");
    }
}
