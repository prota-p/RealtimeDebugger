namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>Result of capturing only one image of a candidate `Screenshot` target (preview in the popover for choosing a target).</summary>
/// <remarks>Not an observation fact but the screen of the OS on the spot. It goes into neither the store, the Flight Recorder nor a Recording. Not exposed in the Control API.</remarks>
/// <param name="Status">Whether it could be captured, or why not.</param>
/// <param name="TargetTitle">Title of the resolved window (the monitor name for `desktop`). null when the window could not be resolved.</param>
/// <param name="Width">Width of the image (after scaling down). 0 when it could not be captured.</param>
/// <param name="Height">Height of the image (after scaling down). 0 when it could not be captured.</param>
/// <param name="Jpeg">The image. Empty when it could not be captured.</param>
public sealed record ScreenshotPreview(ScreenshotPreviewStatus Status, string? TargetTitle, int Width, int Height, ReadOnlyMemory<byte> Jpeg)
{
    public static ScreenshotPreview Failed(ScreenshotPreviewStatus status, string? targetTitle = null) => new(status, targetTitle, 0, 0, ReadOnlyMemory<byte>.Empty);
}

/// <summary>Result of <see cref="ScreenshotPreview"/>.</summary>
public enum ScreenshotPreviewStatus
{
    Captured,

    /// <summary>There is no window matching the candidate now.</summary>
    NoWindow,

    /// <summary>The window exists but is minimized, so no image arrives.</summary>
    Minimized,

    /// <summary>The window exists, but no image arrived during the wait.</summary>
    NoFrame,

    /// <summary>Cannot capture in this environment (no capture port, or the OS does not support it).</summary>
    Unavailable,
}
