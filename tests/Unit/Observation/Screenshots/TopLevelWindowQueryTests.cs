using RealtimeDebugger.Observation.Application.Screenshots;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;
using RealtimeDebugger.Tests.Unit.Observation.Support;
using RealtimeDebugger.Tests.Unit.Support;

namespace RealtimeDebugger.Tests.Unit.Observation.Screenshots;

/// <summary>
/// The preview that captures just one image of a candidate `Screenshot` target: it opens through the same entrance as capture, waits for the first image, and always closes. When it cannot capture, it returns the reason.
/// The capture itself is a fake (tests/Platforms/Windows pins the Windows implementation on a real device).
/// </summary>
public sealed class TopLevelWindowQueryTests
{
    private static readonly ScreenshotTarget Target = ScreenshotTarget.Process(42);

    /// <summary>Returns the first image with the title of the resolved window, and closes the capture. It is encoded smaller than a capture (long edge 480).</summary>
    [Fact]
    public async Task PreviewAsync_ShouldReturnTheFirstFrame_AndCloseTheCapture()
    {
        var capturer = new FakeScreenshotCapturer { Prepare = capture => capture.Enqueue(jpegBytes: 8, width: 480, height: 270) };
        var query = new TopLevelWindowQuery(capturer);

        var preview = await query.PreviewAsync(Target, TestContext.Current.CancellationToken);

        Assert.Equal((ScreenshotPreviewStatus.Captured, "fake window 42", 480, 270, 8), (preview.Status, preview.TargetTitle, preview.Width, preview.Height, preview.Jpeg.Length));
        Assert.True(capturer.LastCapture!.Disposed);
        Assert.Equal(480, capturer.LastOptions!.LongEdgePixels);
    }

    /// <summary>No matching window, minimized, and no picture arriving while waiting are each returned with their own reason (minimized and no picture include the window title).</summary>
    [Fact]
    public async Task PreviewAsync_ShouldSayWhy_WhenNothingIsCaptured()
    {
        var unresolvable = new FakeScreenshotCapturer();
        unresolvable.UnresolvableProcessIds.Add(42);
        var minimized = new FakeScreenshotCapturer { Prepare = capture => capture.State = ScreenshotCaptureState.TargetHidden };
        var silent = new FakeScreenshotCapturer();
        var ct = TestContext.Current.CancellationToken;

        var noWindow = await new TopLevelWindowQuery(unresolvable).PreviewAsync(Target, ct);
        var hidden = await new TopLevelWindowQuery(minimized).PreviewAsync(Target, ct);
        var noFrame = await new TopLevelWindowQuery(silent, frameWait: TimeSpan.Zero).PreviewAsync(Target, ct);
        var unavailable = await new TopLevelWindowQuery().PreviewAsync(Target, ct);

        Assert.Equal((ScreenshotPreviewStatus.NoWindow, (string?)null), (noWindow.Status, noWindow.TargetTitle));
        Assert.Equal((ScreenshotPreviewStatus.Minimized, "fake window 42"), (hidden.Status, hidden.TargetTitle));
        Assert.Equal((ScreenshotPreviewStatus.NoFrame, "fake window 42"), (noFrame.Status, noFrame.TargetTitle));
        Assert.Equal(ScreenshotPreviewStatus.Unavailable, unavailable.Status);
        Assert.True(minimized.LastCapture!.Disposed);
        Assert.True(silent.LastCapture!.Disposed);
    }

    /// <summary>When canceled, it exits with OperationCanceledException, and the capture is closed.</summary>
    [Fact]
    public async Task PreviewAsync_ShouldCloseTheCapture_WhenCanceled()
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capturer = new FakeScreenshotCapturer { Prepare = _ => opened.TrySetResult() };
        using var cancel = new CancellationTokenSource();
        var query = new TopLevelWindowQuery(capturer, frameWait: TimeSpan.FromMinutes(1));

        var preview = query.PreviewAsync(Target, cancel.Token);
        await opened.Task.WaitAsync(UnitTimeouts.Hang, TestContext.Current.CancellationToken);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preview);
        Assert.True(capturer.LastCapture!.Disposed);
    }
}
