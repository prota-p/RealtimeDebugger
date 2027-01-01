using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.WindowsScreenCapture;

/// <summary>Windows implementation of <see cref="IScreenshotCapturer"/>. Enumerates and resolves windows, and starts capture sessions with Windows.Graphics.Capture.</summary>
internal sealed class WindowsScreenshotCapturer : IScreenshotCapturer
{
    public IReadOnlyList<TopLevelWindow> ListWindows()
        => WindowEnumerator.Enumerate()
            .Where(WindowResolution.IsCandidate)
            .Select(w => new TopLevelWindow(w.Title, w.ProcessName, w.ProcessId))
            .ToList();

    public IScreenshotCapture? Open(ScreenshotTarget target, ScreenshotEncodingOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        if (!WgcFrameSource.IsSupported)
        {
            return null;
        }

        if (target.Kind == ScreenshotTargetKind.Desktop)
        {
            return new WindowsScreenshotCapture(WgcFrameSource.ForPrimaryMonitor(), IntPtr.Zero, "Primary monitor", options);
        }

        var windows = WindowEnumerator.Enumerate();
        var resolved = target.Kind == ScreenshotTargetKind.Process
            ? WindowResolution.ResolveProcess(windows, target.ProcessId)
            : WindowResolution.ResolveWindow(windows, target.Window!);
        if (resolved is null)
        {
            return null;
        }

        return new WindowsScreenshotCapture(WgcFrameSource.ForWindow(resolved.Handle), resolved.Handle, resolved.Title, options);
    }
}

/// <summary>Capture session of one target. Reads back the latest frame, and returns null if it is the same as the previous full-size pixels, otherwise the scaled-down + JPEG + thumbnail.</summary>
internal sealed class WindowsScreenshotCapture : IScreenshotCapture
{
    private readonly WgcFrameSource _source;
    private readonly IntPtr _hwnd;
    private readonly ScreenshotEncodingOptions _options;
    private byte[]? _previousPixels;
    private int _previousWidth;
    private int _previousHeight;

    public WindowsScreenshotCapture(WgcFrameSource source, IntPtr hwnd, string targetTitle, ScreenshotEncodingOptions options)
    {
        _source = source;
        _hwnd = hwnd;
        TargetTitle = targetTitle;
        _options = options;
    }

    public string TargetTitle { get; }

    public ScreenshotCaptureState State
    {
        get
        {
            if (_hwnd == IntPtr.Zero)
            {
                return ScreenshotCaptureState.Capturing;
            }

            if (!NativeMethods.IsWindow(_hwnd))
            {
                return ScreenshotCaptureState.TargetLost;
            }

            return NativeMethods.IsIconic(_hwnd) ? ScreenshotCaptureState.TargetHidden : ScreenshotCaptureState.Capturing;
        }
    }

    public ScreenshotImage? TryTakeChanged()
    {
        var frame = _source.TryTakeLatest();
        if (frame is null)
        {
            return null;
        }

        var unchanged = _previousPixels is not null
            && _previousWidth == frame.Width
            && _previousHeight == frame.Height
            && frame.Pixels.AsSpan().SequenceEqual(_previousPixels);
        _previousPixels = frame.Pixels;
        _previousWidth = frame.Width;
        _previousHeight = frame.Height;
        if (unchanged)
        {
            return null;
        }

        using var bitmap = JpegEncoder.ToSoftwareBitmap(frame);
        var (width, height) = JpegEncoder.FitLongEdge(frame.Width, frame.Height, _options.LongEdgePixels);
        var jpeg = JpegEncoder.Encode(bitmap, width, height, _options.JpegQuality);
        var (thumbWidth, thumbHeight) = JpegEncoder.FitLongEdge(frame.Width, frame.Height, _options.ThumbnailLongEdgePixels);
        var thumbnail = JpegEncoder.Encode(bitmap, thumbWidth, thumbHeight, _options.JpegQuality);
        return new ScreenshotImage(width, height, jpeg, thumbnail);
    }

    public void Dispose() => _source.Dispose();
}
