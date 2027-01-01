using RealtimeDebugger.Tests.Platforms.Windows.Support;
using RealtimeDebugger.WindowsScreenCapture;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.Screenshots;

namespace RealtimeDebugger.Tests.Platforms.Windows.RealEnvironment;

// A manual check harness (it only writes images; asserting is not the purpose). It sleeps between captures to pace them for a person to see, so the wait times are written directly.
#pragma warning disable RTD1601

/// <summary>
/// A manual check harness (Explicit; does not run by default). Starts `tests/Debuggees/HeldWindowApp`, covers it with a full-screen window, and with the UI thread held,
/// checks that it can be captured by the same path as the product (<see cref="WindowsScreenshotCapturer"/>), and writes the images to %TEMP%.
/// </summary>
/// <remarks>
/// Run: <c>dotnet run --project tests/Platforms/Windows/RealtimeDebugger.Tests.Platforms.Windows.csproj -- -explicit only</c>
/// </remarks>
[Trait("Category", "Integration")]
public sealed class HeldWindowAppManualCheck
{
    [Fact(Explicit = true)]
    public async Task CaptureHeldWindowApp_ShouldWriteImagesToTemp_WhenCoveredAndHeld()
    {
        var ct = TestContext.Current.CancellationToken;
        var exe = Path.Combine(FindRepositoryRoot(), "tests", "Debuggees", "HeldWindowApp", "bin", "Debug", "net10.0-windows", "HeldWindowApp.exe");
        Assert.True(File.Exists(exe), $"build HeldWindowApp first: {exe}");
        var outDir = Path.Combine(Path.GetTempPath(), "rtd-heldwindowapp-check");
        Directory.CreateDirectory(outDir);

        // The debuggee is shown on the same monitor as the cover (on another monitor it would be captured without being hidden)
        var arguments = $"--block-after 2 --block-ms 20000 --display {TestDisplay.Index}";
        using var process = Process.Start(new ProcessStartInfo(exe, arguments) { RedirectStandardOutput = true, UseShellExecute = false })!;
        try
        {
            var blockStarted = new TaskCompletionSource();
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data?.StartsWith("BlockStarted", StringComparison.Ordinal) == true)
                {
                    blockStarted.TrySetResult();
                }
            };
            process.BeginOutputReadLine();
            await Task.Delay(1500, ct);

            using var cover = CoverWindow.Show();
            await Task.Delay(500, ct);

            var capturer = new WindowsScreenshotCapturer();
            using var capture = capturer.Open(ScreenshotTarget.Process(process.Id), ScreenshotEncodingOptions.Default);
            Assert.NotNull(capture);
            TestContext.Current.TestOutputHelper?.WriteLine($"target: {capture.TargetTitle}");

            var beforeHeld = await PollAsync(capture, ct);
            Assert.NotNull(beforeHeld);
            File.WriteAllBytes(Path.Combine(outDir, "covered-animating.jpg"), beforeHeld.Jpeg.ToArray());

            // Keeps polling every 100 ms like the product's worker. When the pool (2 frames) is full, later changes do not arrive,
            // so to get the screen just before the hold it must keep picking frames up until the hold
            ScreenshotImage? last = null;
            var deadline = Task.WhenAny(blockStarted.Task, Task.Delay(TimeSpan.FromSeconds(10), ct));
            while (!deadline.IsCompleted)
            {
                last = capture.TryTakeChanged() ?? last;
                await Task.Delay(100, ct);
            }

            for (var i = 0; i < 10; i++)
            {
                last = capture.TryTakeChanged() ?? last;
                await Task.Delay(100, ct);
            }

            Assert.NotNull(last);
            File.WriteAllBytes(Path.Combine(outDir, "covered-held.jpg"), last.Jpeg.ToArray());
            Assert.Equal(ScreenshotCaptureState.Capturing, capture.State);
            TestContext.Current.TestOutputHelper?.WriteLine($"written: {outDir} ({beforeHeld.Width}x{beforeHeld.Height}, {beforeHeld.Jpeg.Length} / {last.Jpeg.Length} bytes)");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    private static async Task<ScreenshotImage?> PollAsync(IScreenshotCapture capture, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            if (capture.TryTakeChanged() is { } image)
            {
                return image;
            }

            await Task.Delay(100, ct);
        }

        return null;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RealtimeDebugger.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    /// <summary>A full-screen, topmost window for hiding the target (on the monitor of <see cref="TestDisplay"/>).</summary>
    private sealed class CoverWindow : IDisposable
    {
        private Form? _form;
        private Thread? _thread;

        public static CoverWindow Show()
        {
            var cover = new CoverWindow();
            var shown = new ManualResetEventSlim();
            cover._thread = new Thread(() =>
            {
                // Maximizing takes effect on the monitor holding the position at handle creation, so the location is decided first and then it is maximized
                cover._form = new Form
                {
                    Text = "COVER",
                    TopMost = true,
                    FormBorderStyle = FormBorderStyle.None,
                    StartPosition = FormStartPosition.Manual,
                    Location = TestDisplay.Bounds.Location,
                    WindowState = FormWindowState.Maximized,
                    BackColor = Color.DarkSlateBlue,
                };
                cover._form.Shown += (_, _) => shown.Set();
                Application.Run(cover._form);
            })
            { IsBackground = true };
            cover._thread.SetApartmentState(ApartmentState.STA);
            cover._thread.Start();
            shown.Wait();
            return cover;
        }

        public void Dispose()
        {
            _form?.BeginInvoke(_form.Close);
            _thread?.Join(TimeSpan.FromSeconds(5));
        }
    }
}
