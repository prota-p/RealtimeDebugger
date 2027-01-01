using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using static RealtimeDebugger.Tests.Unit.Observation.Screenshots.ScreenshotCaptureWorkerHarness;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>
/// The debugger's log says when the capture of a run starts and stops. Capture begins without any operation and goes on with the UI closed,
/// so the terminal is what is left to whoever runs the debugger without its UI.
/// </summary>
public sealed class ScreenshotCaptureLogTests : IDisposable
{
    private readonly ScreenshotCaptureWorkerHarness _harness = new();
    private readonly RecordingLogger _log = new();

    public void Dispose() => _harness.Dispose();

    /// <summary>One line when capture starts and one when it stops, with the run, the kind of target and why it stopped. Cycles in which nothing changes add no line.</summary>
    [Fact]
    public void Log_ShouldSayWhenCaptureStartsAndStops_OncePerTransition()
    {
        var worker = _harness.CreateWorker(logger: _log);
        var process = _harness.RegisterRun();

        worker.RunOnce();
        worker.RunOnce();
        _harness.Capturer.Capture(ProcessId).State = ScreenshotCaptureState.TargetHidden;
        worker.RunOnce();
        worker.RunOnce();

        Assert.Equal(
            [
                $"Screen capture started: {process.ProcessName} (RunId={_harness.RunId}, target=Process)",
                $"Screen capture stopped: {process.ProcessName} (RunId={_harness.RunId}, target=Process, reason=Minimized)",
            ],
            _log.Lines);
    }

    /// <summary>The title of the captured window is not written to the log (a title can carry file names and the like).</summary>
    [Fact]
    public void Log_ShouldNotContainTheWindowTitle()
    {
        var worker = _harness.CreateWorker(logger: _log);
        _harness.RegisterRun();

        worker.RunOnce();

        Assert.NotEmpty(_log.Lines);
        Assert.DoesNotContain(_log.Lines, line => line.Contains(_harness.Capturer.Capture(ProcessId).TargetTitle, StringComparison.Ordinal));
    }

    /// <summary>A run whose capture never starts (no window matches) writes no line.</summary>
    [Fact]
    public void Log_ShouldStaySilent_WhileNothingIsCaptured()
    {
        var worker = _harness.CreateWorker(logger: _log);
        _harness.Capturer.UnresolvableProcessIds.Add(ProcessId);
        _harness.RegisterRun();

        worker.RunOnce();
        worker.RunOnce();

        Assert.Empty(_log.Lines);
    }

    private sealed class RecordingLogger : ILogger<ScreenshotCaptureWorker>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Information)
            {
                Lines.Add(formatter(state, exception));
            }
        }
    }
}
