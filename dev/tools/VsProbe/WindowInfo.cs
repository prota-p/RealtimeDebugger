using System.Text;

namespace RealtimeDebugger.VsProbe;

/// <summary>A visible top-level window. The rectangle is in physical pixels of the screen.</summary>
internal sealed record WindowInfo(nint Handle, string Title, string ClassName, int X, int Y, int Width, int Height)
{
    public override string ToString() => $"0x{Handle:X} \"{Title}\" class={ClassName} [{X},{Y},{Width}x{Height}]";

    /// <summary>The visible windows of a process (of all processes when null), from front to back.</summary>
    public static IReadOnlyList<WindowInfo> All(int? pid)
    {
        List<WindowInfo> windows = [];
        NativeMethods.EnumWindows(
            (handle, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(handle, out var owner);
                if ((pid is null || owner == pid) && NativeMethods.IsWindowVisible(handle) && Read(handle) is { Width: > 1, Height: > 1 } window)
                {
                    windows.Add(window);
                }

                return true;
            },
            0);
        return windows;
    }

    /// <summary>The window chosen by <c>--window</c>, or the largest one of the process (the main window).</summary>
    public static WindowInfo Select(CommandOptions options)
    {
        var windows = All(options.Pid);
        if (options.Find("window") is { } title)
        {
            return FindByTitle(windows, title)
                ?? throw new TargetNotFoundException($"no window has \"{title}\" in its title: {string.Join(" / ", windows.Select(window => window.Title))}");
        }

        return windows.MaxBy(window => (long)window.Width * window.Height)
            ?? throw new TargetNotFoundException($"process {options.Pid} has no visible window");
    }

    /// <summary>The window chosen by <c>--any</c>, whatever process owns it (a console window belongs to the terminal, not to Visual Studio).</summary>
    public static WindowInfo SelectFromAllProcesses(CommandOptions options)
    {
        var title = options.Require("any");
        if (title.Length == 0)
        {
            throw new UsageException("--any needs a part of the title");
        }

        return FindByTitle(All(pid: null), title) ?? throw new TargetNotFoundException($"no window has \"{title}\" in its title");
    }

    private static WindowInfo? FindByTitle(IReadOnlyList<WindowInfo> windows, string title) =>
        windows.FirstOrDefault(window => window.Title.Contains(title, StringComparison.OrdinalIgnoreCase));

    private static WindowInfo Read(nint handle)
    {
        var title = new StringBuilder(512);
        NativeMethods.GetWindowText(handle, title, title.Capacity);
        var className = new StringBuilder(256);
        NativeMethods.GetClassName(handle, className, className.Capacity);
        NativeMethods.GetWindowRect(handle, out var rect);
        return new WindowInfo(handle, title.ToString(), className.ToString(), rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
    }
}
