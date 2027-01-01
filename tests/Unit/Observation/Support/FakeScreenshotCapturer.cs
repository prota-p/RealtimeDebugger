using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>A fake of the port for capturing. The capture itself is pinned on a real device by the tests of the Windows implementation (tests/Platforms/Windows), so only the accumulating side is looked at here.</summary>
internal sealed class FakeScreenshotCapturer : IScreenshotCapturer
{
    private readonly Dictionary<int, FakeScreenshotCapture> _capturesByProcessId = [];

    /// <summary>Returns null when <see cref="Open"/> is called with one of these process ids (reproduces Unbound).</summary>
    public HashSet<int> UnresolvableProcessIds { get; } = [];

    public int OpenCount { get; private set; }

    /// <summary>Prepares the images and state to return in an opened capture (for when it is opened on another thread and preparing it after taking it out would be too late).</summary>
    public Action<FakeScreenshotCapture>? Prepare { get; set; }

    public FakeScreenshotCapture? LastCapture { get; private set; }

    /// <summary>The parameters of downscaling and encoding passed to the last <see cref="Open"/>.</summary>
    public ScreenshotEncodingOptions? LastOptions { get; private set; }

    public IReadOnlyList<TopLevelWindow> ListWindows() => [];

    public IScreenshotCapture? Open(ScreenshotTarget target, ScreenshotEncodingOptions options)
    {
        OpenCount++;
        LastOptions = options;
        if (UnresolvableProcessIds.Contains(target.ProcessId))
        {
            return null;
        }

        var capture = new FakeScreenshotCapture($"fake window {target.ProcessId}");
        _capturesByProcessId[target.ProcessId] = capture;
        Prepare?.Invoke(capture);
        LastCapture = capture;
        return capture;
    }

    /// <summary>Takes out an open capture, to prepare the images and state to return next.</summary>
    public FakeScreenshotCapture Capture(int processId) => _capturesByProcessId[processId];
}

/// <summary>A fake for one target. Returns images in the order they were queued in <see cref="NextImages"/>, and null when it is empty (no change).</summary>
internal sealed class FakeScreenshotCapture(string targetTitle) : IScreenshotCapture
{
    public Queue<ScreenshotImage> NextImages { get; } = new();

    public string TargetTitle { get; } = targetTitle;

    public ScreenshotCaptureState State { get; set; } = ScreenshotCaptureState.Capturing;

    public bool Disposed { get; private set; }

    /// <summary>The exception thrown at the next <see cref="TryTakeChanged"/> (reproduces a capture failure).</summary>
    public Exception? Failure { get; set; }

    public ScreenshotImage? TryTakeChanged()
    {
        if (Failure is { } failure)
        {
            Failure = null;
            throw failure;
        }

        return NextImages.Count > 0 ? NextImages.Dequeue() : null;
    }

    public void Dispose() => Disposed = true;

    /// <summary>Queues one image of the given number of bytes (the size can be given in order to cross the eviction threshold).</summary>
    public FakeScreenshotCapture Enqueue(int jpegBytes = 16, int width = 1280, int height = 720)
    {
        NextImages.Enqueue(new ScreenshotImage(width, height, new byte[jpegBytes], new byte[4]));
        return this;
    }
}
