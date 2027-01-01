using RealtimeDebugger.WindowsScreenCapture;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Tests.Platforms.Windows.Unit;

public sealed class WindowResolutionTests
{
    private static VisibleWindow Window(int pid, string title, int width = 800, int height = 600, string processName = "app", bool tool = false, bool cloaked = false)
        => new(new IntPtr(pid * 16 + title.Length), pid, processName, title, width, height, tool, cloaked);

    [Fact]
    public void ResolveProcess_ShouldPickLargestCandidate_OfThatProcess()
    {
        var windows = new[]
        {
            Window(10, "small", 200, 100),
            Window(10, "large", 1600, 900),
            Window(11, "other", 1920, 1080),
        };

        var resolved = WindowResolution.ResolveProcess(windows, 10);

        Assert.Equal("large", resolved?.Title);
    }

    [Fact]
    public void ResolveProcess_ShouldSkipUntitledToolAndCloakedWindows()
    {
        var windows = new[]
        {
            Window(10, "", 1600, 900),
            Window(10, "tool", 1600, 900, tool: true),
            Window(10, "cloaked", 1600, 900, cloaked: true),
        };

        Assert.Null(WindowResolution.ResolveProcess(windows, 10));
    }

    [Fact]
    public void ResolveWindow_ShouldMatchTitleIgnoringCase_AndOptionalProcessName()
    {
        var windows = new[]
        {
            Window(10, "BlazorApp1 - Google Chrome", processName: "chrome"),
            Window(11, "BlazorApp1 - Microsoft Edge", 1920, 1080, processName: "msedge"),
        };

        Assert.Equal("chrome", WindowResolution.ResolveWindow(windows, new WindowSelector("blazorapp1", "Chrome"))?.ProcessName);
        Assert.Equal("msedge", WindowResolution.ResolveWindow(windows, new WindowSelector("BlazorApp1"))?.ProcessName);
        Assert.Null(WindowResolution.ResolveWindow(windows, new WindowSelector("ConsoleApp1")));
    }

    [Fact]
    public void WindowSelector_ShouldRejectBlankTitle()
    {
        Assert.Throws<ArgumentException>(() => new WindowSelector("  "));
        Assert.Null(new WindowSelector("x", "  ").ProcessName);
    }

    [Fact]
    public void ScreenshotTarget_Process_ShouldRejectNonPositivePid()
        => Assert.Throws<ArgumentOutOfRangeException>(() => ScreenshotTarget.Process(0));
}
