using System.Diagnostics;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.WindowsScreenCapture;

/// <summary>One enumerated visible top-level window. Input of the resolution rules, with only the outline needed for the judgment.</summary>
internal sealed record VisibleWindow(
    IntPtr Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    int Width,
    int Height,
    bool IsToolWindow,
    bool IsCloaked)
{
    public int Area => Math.Max(0, Width) * Math.Max(0, Height);
}

/// <summary>Rules for resolving a `process` / `window` target to a window (pure functions). <see cref="WindowEnumerator"/> does the enumeration.</summary>
internal static class WindowResolution
{
    /// <summary>Window that can be a capture candidate: has a title, and is neither a tool window nor cloaked (another virtual desktop, a hidden UWP).</summary>
    public static bool IsCandidate(VisibleWindow window)
        => window.Title.Length > 0 && !window.IsToolWindow && !window.IsCloaked;

    /// <summary>`process`: the largest in area among the candidate windows of the PID. A legacy conhost window is enumerated with the PID of the client, so this finds it.</summary>
    public static VisibleWindow? ResolveProcess(IEnumerable<VisibleWindow> windows, int processId)
        => windows.Where(w => w.ProcessId == processId && IsCandidate(w)).MaxBy(w => w.Area);

    /// <summary>`window`: the largest in area among the candidate windows that match the selector.</summary>
    public static VisibleWindow? ResolveWindow(IEnumerable<VisibleWindow> windows, WindowSelector selector)
        => windows.Where(w => IsCandidate(w) && selector.Matches(w.Title, w.ProcessName)).MaxBy(w => w.Area);
}

/// <summary>Enumeration of the visible top-level windows (Win32).</summary>
internal static class WindowEnumerator
{
    public static List<VisibleWindow> Enumerate()
    {
        var result = new List<VisibleWindow>();
        var shell = NativeMethods.GetShellWindow();
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == shell || !NativeMethods.IsWindowVisible(hwnd))
            {
                return true;
            }

            if (NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOTOWNER) != hwnd)
            {
                return true;
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            NativeMethods.GetWindowRect(hwnd, out var rect);
            var exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            result.Add(new VisibleWindow(
                hwnd,
                (int)pid,
                ProcessNameOf((int)pid),
                NativeMethods.GetWindowText(hwnd),
                rect.Width,
                rect.Height,
                (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0,
                NativeMethods.IsCloaked(hwnd)));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    private static string ProcessNameOf(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            // The process ended between the enumeration and the query
            return string.Empty;
        }
    }
}
