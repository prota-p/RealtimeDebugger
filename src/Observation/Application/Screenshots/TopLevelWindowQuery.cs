using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>
/// Queries to the OS screen on the spot: "the list of top-level windows that exist now", and a preview that captures just one screenshot of a candidate `Screenshot` target.
/// The list is material for assembling the specifier of a `window` target, and the UI dialog and `GET /api/windows` of the Control API read this same place. Only the UI dialog uses the preview.
/// </summary>
/// <remarks>
/// These are not Execution Facts (not what the debugger learned about the debuggee, but the current appearance queried from the OS on the spot), so
/// they are in neither the Flight Recorder nor Recordings. If the port for capturing is not registered, the list is empty and the preview cannot be captured (other than Windows).
/// </remarks>
internal sealed class TopLevelWindowQuery(IScreenshotCapturer? capturer = null, TimeProvider? timeProvider = null, TimeSpan? frameWait = null)
{
    // The preview is one image in a dialog, so encode it smaller than a capture (long edge 1280).
    private static readonly ScreenshotEncodingOptions PreviewEncoding = ScreenshotEncodingOptions.Default with { LongEdgePixels = 480 };
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(30);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _frameWait = frameWait ?? TimeSpan.FromSeconds(1);

    public IReadOnlyList<TopLevelWindow> ListWindows() => capturer?.ListWindows() ?? [];

    /// <summary>
    /// Opens the candidate with the same resolution as capturing, waits for the first screenshot, and closes it (the limit is <c>frameWait</c>). Captures off the caller's thread.
    /// If canceled, <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task<ScreenshotPreview> PreviewAsync(ScreenshotTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        return capturer is null
            ? Task.FromResult(ScreenshotPreview.Failed(ScreenshotPreviewStatus.Unavailable))
            : Task.Run(() => TakeOneAsync(capturer, target, cancellationToken), cancellationToken);
    }

    private async Task<ScreenshotPreview> TakeOneAsync(IScreenshotCapturer source, ScreenshotTarget target, CancellationToken cancellationToken)
    {
        using var capture = source.Open(target, PreviewEncoding);
        if (capture is null)
        {
            return ScreenshotPreview.Failed(ScreenshotPreviewStatus.NoWindow);
        }

        var started = _time.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (capture.State)
            {
                case ScreenshotCaptureState.TargetLost:
                    return ScreenshotPreview.Failed(ScreenshotPreviewStatus.NoWindow);
                case ScreenshotCaptureState.TargetHidden:
                    return ScreenshotPreview.Failed(ScreenshotPreviewStatus.Minimized, capture.TargetTitle);
            }

            if (capture.TryTakeChanged() is { } image)
            {
                return new ScreenshotPreview(ScreenshotPreviewStatus.Captured, capture.TargetTitle, image.Width, image.Height, image.Jpeg);
            }

            if (_time.GetElapsedTime(started) >= _frameWait)
            {
                return ScreenshotPreview.Failed(ScreenshotPreviewStatus.NoFrame, capture.TargetTitle);
            }

            await Task.Delay(PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }
}
