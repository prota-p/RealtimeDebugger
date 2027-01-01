using RealtimeDebugger.Tests.Harness;
using RealtimeDebugger.Tests.Platforms.Windows.Support;
using RealtimeDebugger.WindowsScreenCapture;
using System.Drawing;
using System.Windows.Forms;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Tests.Platforms.Windows.RealEnvironment;

/// <summary>Captures a WinForms window of its own process on a real machine (with a desktop). Pins down that the capture path works, that no change gives null, and that destruction is detected.</summary>
[Trait("Category", "Integration")]
public sealed class WindowsScreenshotCaptureTests
{
    private static readonly ScreenshotEncodingOptions Options = new(320, 64, 75);

    /// <summary>
    /// The time window of the negative check (that "no image comes out without a change"). It is longer than the arrival of the first frame (100 to 200 ms), so that it looks after the following frames have arrived.
    /// </summary>
    private static readonly TimeSpan UnchangedWindow = TimeSpan.FromMilliseconds(500);

    [Fact]
    public async Task ProcessTarget_ShouldCaptureOwnWindow_ThenReturnNullWhileUnchanged_ThenTargetLostAfterClose()
    {
        var ct = TestContext.Current.CancellationToken;
        if (!TestDisplay.IsSessionShown())
        {
            Assert.Skip("This session is disconnected, so DWM composes nothing and Windows.Graphics.Capture delivers no frames. Run it from a connected session.");
        }

        using var window = TestWindow.Show("WindowsScreenCapture.Tests target");
        var capturer = new WindowsScreenshotCapturer();

        using var capture = capturer.Open(ScreenshotTarget.Process(Environment.ProcessId), Options);
        Assert.NotNull(capture);
        Assert.Contains("WindowsScreenCapture.Tests target", capture.TargetTitle);
        Assert.Equal(ScreenshotCaptureState.Capturing, capture.State);

        // The first frame arrives 100 to 200 ms after StartCapture
        var first = await TestWait.UntilAsync(
            () => capture.TryTakeChanged(),
            image => image is not null,
            "first screenshot image captured",
            ct);
        Assert.NotNull(first);
        Assert.Equal(0xFF, first.Jpeg.Span[0]);
        Assert.Equal(0xD8, first.Jpeg.Span[1]);
        Assert.True(Math.Max(first.Width, first.Height) <= Options.LongEdgePixels, $"{first.Width}x{first.Height}");
        Assert.True(first.Thumbnail.Length > 0 && first.Thumbnail.Length < first.Jpeg.Length);

        // While the window content does not change, even if a frame has arrived it has the same pixels, so null (negative check)
        await Task.Delay(UnchangedWindow, ct);
        Assert.Null(capture.TryTakeChanged());

        window.Dispose();
        Assert.Equal(ScreenshotCaptureState.TargetLost, capture.State);
    }

    [Fact]
    public void WindowTarget_WithNoMatchingWindow_ShouldReturnNull()
    {
        var capturer = new WindowsScreenshotCapturer();

        var capture = capturer.Open(ScreenshotTarget.OfWindow(new WindowSelector("no-such-window-" + Guid.NewGuid())), Options);

        Assert.Null(capture);
    }

    [Fact]
    public void ListWindows_ShouldIncludeOwnVisibleWindow()
    {
        using var window = TestWindow.Show("WindowsScreenCapture.Tests list");

        var windows = new WindowsScreenshotCapturer().ListWindows();

        Assert.Contains(windows, w => w.ProcessId == Environment.ProcessId && w.Title.Contains("list"));
    }

    /// <summary>Shows a Form on a dedicated STA thread, and on Dispose closes it and waits until the window is destroyed.</summary>
    /// <remarks>
    /// It has no title bar (<see cref="FormBorderStyle.None"/>), because if switching between active and inactive
    /// redraws a title bar, pinning down that "<c>TryTakeChanged()</c> is null without a change" becomes flaky.
    /// </remarks>
    private sealed class TestWindow : IDisposable
    {
        private static readonly Size WindowSize = new(640, 400);

        private Form? _form;
        private Thread? _thread;

        public static TestWindow Show(string title)
        {
            var window = new TestWindow();
            var shown = new ManualResetEventSlim();
            window._thread = new Thread(() =>
            {
                window._form = new Form
                {
                    Text = title,
                    ClientSize = WindowSize,
                    BackColor = Color.SteelBlue,
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Location = TestDisplay.CenterFor(WindowSize),
                };
                window._form.Controls.Add(new Label { Text = title, Dock = DockStyle.Fill, ForeColor = Color.White, Font = new Font("Segoe UI", 24), TextAlign = ContentAlignment.MiddleCenter });
                window._form.Shown += (_, _) => shown.Set();
                Application.Run(window._form);
            })
            { IsBackground = true };
            window._thread.SetApartmentState(ApartmentState.STA);
            window._thread.Start();
            shown.Wait();
            return window;
        }

        public void Dispose()
        {
            var form = Interlocked.Exchange(ref _form, null);
            if (form is null)
            {
                return;
            }

            form.BeginInvoke(form.Close);
            // The Form is disposed and the HWND destroyed when Application.Run returns (it is still alive at FormClosed)
            _thread!.Join(TestTimeouts.Condition);
        }
    }
}
