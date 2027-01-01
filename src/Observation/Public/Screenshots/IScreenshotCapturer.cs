using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>Port for how a `Screenshot` is captured. The host (OS-dependent implementation) implements it and registers it in DI, and the capture worker of Observation calls <see cref="Open"/> per run.</summary>
/// <remarks>If not registered, no capture takes place (such as a host other than Windows). Capture is limited to methods that do not interfere with the debuggee (host.md「撮影（WindowsScreenCapture）」).</remarks>
public interface IScreenshotCapturer
{
    /// <summary>List of the top-level windows that exist now (material for building the selector of a `window` target).</summary>
    IReadOnlyList<TopLevelWindow> ListWindows();

    /// <summary>Resolves the target and starts capturing. null if there is no matching window (Unbound).</summary>
    IScreenshotCapture? Open(ScreenshotTarget target, ScreenshotEncodingOptions options);
}

/// <summary>Capture session for one target. A poll type where <see cref="TryTakeChanged"/> is called every cycle, with no events.</summary>
public interface IScreenshotCapture : IDisposable
{
    /// <summary>Title of the resolved window (the monitor name for `desktop`).</summary>
    string TargetTitle { get; }

    /// <summary>Current state of the target. Evaluated on every call.</summary>
    ScreenshotCaptureState State { get; }

    /// <summary>One encoded image if the screen changed since the previous call, or null if it did not change or there is no new frame.</summary>
    ScreenshotImage? TryTakeChanged();
}

/// <summary>State of the target. A capture that became <see cref="TargetLost"/> is closed and resolved again.</summary>
public enum ScreenshotCaptureState
{
    Capturing,

    /// <summary>Minimized. No frames arrive (resumes when restored).</summary>
    TargetHidden,

    /// <summary>The window was destroyed.</summary>
    TargetLost,
}

/// <summary>Result of one capture. Not full size; already scaled down and encoded with <see cref="ScreenshotEncodingOptions"/>.</summary>
public sealed record ScreenshotImage(int Width, int Height, ReadOnlyMemory<byte> Jpeg, ReadOnlyMemory<byte> Thumbnail);

/// <summary>Parameters for scaling down and encoding (settings of the mechanism. Not the intent).</summary>
public sealed record ScreenshotEncodingOptions(int LongEdgePixels, int ThumbnailLongEdgePixels, int JpegQuality)
{
    /// <summary>Values the capture worker uses. Long edge 1280, thumbnail long edge 160 (so that the Timeline track does not decode the full size), JPEG quality 75.</summary>
    public static ScreenshotEncodingOptions Default { get; } = new(1280, 160, 75);

    /// <summary>Lower limit of the long edge that can be specified in the intent (`longEdge` of `Screenshot`). Same as the long edge of the thumbnail.</summary>
    public const int MinLongEdgePixels = 160;

    /// <summary>Upper limit of the long edge that can be specified in the intent.</summary>
    public const int MaxLongEdgePixels = 3840;

    /// <summary>Values with `longEdge` of the intent applied (the default if omitted).</summary>
    public static ScreenshotEncodingOptions ForLongEdge(int? longEdge)
        => longEdge is { } pixels ? Default with { LongEdgePixels = pixels } : Default;

    public static bool IsValidLongEdge(int? longEdge)
        => longEdge is not { } pixels || pixels is >= MinLongEdgePixels and <= MaxLongEdgePixels;
}

/// <summary>Outline of one top-level window (a candidate for a `window` target).</summary>
/// <param name="Title">Title of the window (source of the string to write in `window.titleContains`).</param>
/// <param name="ProcessName">Name of the process that owns the window (can be narrowed with `window.processName`).</param>
/// <param name="ProcessId">Id of the process that owns the window.</param>
[Governance.ExternalShape]
public sealed record TopLevelWindow(string Title, string ProcessName, int ProcessId);
