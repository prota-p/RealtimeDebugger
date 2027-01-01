using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Infrastructure.Screenshots;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Observation.Application.Files;
using static RealtimeDebugger.Tests.Unit.Observation.Screenshots.ScreenshotCaptureWorkerHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>
/// It is not silent when a capture failed, cannot be made, or the index could not be written. The interval is closed with the reason of the failure, being unable to capture becomes a lamp,
/// and an index that could not be written is rewritten at the next write (memory and disk are never left inconsistent).
/// </summary>
public sealed class ScreenshotCaptureWorkerFailureTests : IDisposable
{
    private readonly ScreenshotCaptureWorkerHarness _harness = new();

    public void Dispose() => _harness.Dispose();

    /// <summary>When the capture of one run fails with an exception, the interval is closed as "failed" (it must not be read as "the user stopped it"). The capture is retried in the next cycle.</summary>
    [Fact]
    public void CaptureThatThrows_ShouldCloseTheIntervalAsFailed_AndRetry()
    {
        var worker = _harness.CreateWorker();
        _harness.RegisterRun();
        worker.RunOnce();
        _harness.AdvanceTickTo(worker, 10);
        _harness.Capturer.Capture(ProcessId).Failure = new InvalidOperationException("device lost");

        worker.RunOnce();

        Assert.Contains(_harness.ReadLines().Where(IsCoverage), line => line.Contains("\"state\":\"stopped\"") && line.Contains("\"reason\":\"failed\""));
        worker.RunOnce();
        Assert.Equal(ScreenshotCoverageState.Capturing, _harness.CoverageOf(worker).State);
    }

    /// <summary>When the worker itself stops with an exception, the interval is closed as "failed", and being unable to capture becomes a lamp and is notified.</summary>
    [Fact]
    public void WorkerThatStops_ShouldCloseAsFailed_AndReportItCannotCapture()
    {
        var worker = _harness.CreateWorker();
        var notified = 0;
        worker.AvailabilityChanged += () => notified++;
        _harness.RegisterRun();
        worker.RunOnce();
        Assert.Equal(ScreenshotCaptureAvailability.Available, worker.Availability);

        worker.ReportWorkerFailed(new InvalidOperationException("loop failed"));

        Assert.Equal(ScreenshotCaptureAvailability.Stopped, worker.Availability);
        Assert.Equal(1, notified);
        Assert.Contains(_harness.ReadLines().Where(IsCoverage), line => line.Contains("\"reason\":\"failed\""));
    }

    /// <summary>When the debugger stops, the interval is closed as "the debugger stopped", not "the user stopped it".</summary>
    [Fact]
    public void DebuggerStop_ShouldCloseTheIntervalAsDebuggerStopped()
    {
        var worker = _harness.CreateWorker();
        _harness.RegisterRun();
        worker.RunOnce();

        worker.CloseAll(CoverageStopReason.DebuggerStopped);

        Assert.Contains(_harness.ReadLines().Where(IsCoverage), line => line.Contains("\"reason\":\"debugger-stopped\""));
        Assert.DoesNotContain(_harness.ReadLines().Where(IsCoverage), line => line.Contains("\"reason\":\"disabled\""));
    }

    /// <summary>A debugger without a capture implementation or without an output destination has "cannot capture" as a lamp (capture does not start even if there is an intent).</summary>
    [Fact]
    public void Availability_ShouldSayWhyItCannotCapture()
    {
        var withoutCapturer = new ScreenshotCaptureWorker(
            NullLogger<ScreenshotCaptureWorker>.Instance,
            new DebuggerHostOptions { RtdRootPath = _harness.RootPath },
            _harness.Processes,
            ScreenshotTestData.ProcessIntent(),
            new FileScreenshotStore(),
            _harness.TimeProvider,
            capturer: null);
        var withoutOutput = new ScreenshotCaptureWorker(
            NullLogger<ScreenshotCaptureWorker>.Instance,
            new DebuggerHostOptions { RtdRootPath = null },
            _harness.Processes,
            ScreenshotTestData.ProcessIntent(),
            new FileScreenshotStore(),
            _harness.TimeProvider,
            _harness.Capturer);

        Assert.Equal(ScreenshotCaptureAvailability.NotSupported, withoutCapturer.Availability);
        Assert.Equal(ScreenshotCaptureAvailability.NoOutput, withoutOutput.Availability);
    }

    /// <summary>
    /// When appending to the index fails, the lines in memory are kept, and the whole index is rewritten at the next write (the index on disk does not stay with lines missing).
    /// If it stops before the rewrite, the file has lines missing, so the first failure becomes a mark on the run (only once even if failures continue).
    /// </summary>
    [Fact]
    public void IndexAppendThatFails_ShouldMarkTheRunOnce_AndBeRepairedByTheNextWrite()
    {
        var store = new FlakyScreenshotStore();
        var gaps = new CapturingGapReporter();
        var worker = _harness.CreateWorker(store: store, gapReporter: gaps);
        _harness.RegisterRun();
        worker.RunOnce();

        store.FailNextAppends = 1;
        _harness.AdvanceTickTo(worker, 10);
        _harness.Capturer.Capture(ProcessId).Enqueue();
        worker.RunOnce();
        Assert.DoesNotContain(_harness.ReadLines(), line => line.Contains("\"tick\":10,") && IsFrame(line));
        Assert.Single(worker.Indexes[_harness.RunId].Index.Rows.OfType<ScreenshotFrameRow>());

        _harness.AdvanceTickTo(worker, 20);
        _harness.Capturer.Capture(ProcessId).Enqueue();
        worker.RunOnce();

        var frames = _harness.ReadLines().Where(IsFrame).ToList();
        Assert.Equal(2, frames.Count);
        Assert.Contains(frames, line => line.Contains("\"tick\":10,"));
        Assert.Equal([(_harness.RunId, (Guid?)null, (string?)null)], gaps.Reports);
    }

    /// <summary>A store that makes appends fail the given number of times (otherwise real).</summary>
    private sealed class FlakyScreenshotStore : IScreenshotStore
    {
        private readonly FileScreenshotStore _inner = new();

        public int FailNextAppends { get; set; }

        public void AppendIndexLine(string indexFilePath, string line)
        {
            if (FailNextAppends > 0)
            {
                FailNextAppends--;
                throw new IOException("disk full");
            }

            _inner.AppendIndexLine(indexFilePath, line);
        }

        public void ReplaceIndexAtomic(string indexFilePath, IReadOnlyList<string> lines) => _inner.ReplaceIndexAtomic(indexFilePath, lines);

        public void WriteImage(string filePath, ReadOnlyMemory<byte> content) => _inner.WriteImage(filePath, content);

        public void DeleteImage(string filePath) => _inner.DeleteImage(filePath);

        public ReadResult<ReadOnlyMemory<byte>> ReadImage(string filePath) => _inner.ReadImage(filePath);

        public ReadResult<IReadOnlyList<string>> ReadIndexLines(string indexFilePath) => _inner.ReadIndexLines(indexFilePath);
    }
}
