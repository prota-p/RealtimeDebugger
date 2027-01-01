using System.Globalization;
using System.Runtime.InteropServices;

namespace RealtimeDebugger.VsProbe;

/// <summary>Commands on whole windows, by window messages.</summary>
internal static class WindowCommands
{
    public static void List(CommandOptions options)
    {
        foreach (var window in WindowInfo.All(options.Pid))
        {
            Console.WriteLine(window);
        }
    }

    public static void Resize(CommandOptions options)
    {
        var window = WindowInfo.Select(options).Handle;
        var (width, height) = (options.RequireInt("w"), options.RequireInt("h"));

        // A maximized window ignores the size
        NativeMethods.ShowWindow(window, NativeMethods.SwRestore);
        NativeMethods.SetWindowPos(
            window, 0, options.GetInt("x", 0), options.GetInt("y", 0), width, height,
            NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
        Console.WriteLine("ok");
    }

    public static void Close(CommandOptions options)
    {
        var window = WindowInfo.SelectFromAllProcesses(options);
        NativeMethods.PostMessage(window.Handle, NativeMethods.WmClose, 0, 0);
        Console.WriteLine($"closed: {window}");
    }

    public static void SendKeys(CommandOptions options)
    {
        var window = WindowInfo.Select(options).Handle;
        var target = options.Has("focus") ? FocusedWindow(window) : window;

        foreach (var character in options.Find("text") ?? "")
        {
            NativeMethods.PostMessage(target, NativeMethods.WmChar, character, 1);
            Thread.Sleep(30);
        }

        if (options.Find("alt") is { Length: > 0 } letter)
        {
            // Bit 29 of lParam says that Alt is held down; bits 30 and 31 mark a release
            const nint AltDown = 0x20000001;
            const nint AltHeldKeyUp = unchecked((int)0xE0000001);
            var key = (nint)char.ToUpperInvariant(letter[0]);
            NativeMethods.PostMessage(target, NativeMethods.WmSysKeyDown, NativeMethods.VkMenu, AltDown);
            NativeMethods.PostMessage(target, NativeMethods.WmSysKeyDown, key, AltDown);
            NativeMethods.PostMessage(target, NativeMethods.WmSysKeyUp, key, AltHeldKeyUp);
            NativeMethods.PostMessage(target, NativeMethods.WmKeyUp, NativeMethods.VkMenu, KeyUp);
        }

        foreach (var code in options.Find("vk")?.Split(',') ?? [])
        {
            if (!int.TryParse(code, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var key))
            {
                throw new UsageException($"--vk takes hexadecimal virtual key codes: {code}");
            }

            NativeMethods.PostMessage(target, NativeMethods.WmKeyDown, key, 1);
            NativeMethods.PostMessage(target, NativeMethods.WmKeyUp, key, KeyUp);
            Thread.Sleep(50);
        }

        Console.WriteLine("ok");
    }

    /// <summary>The only command that presses a real key: Windows refuses SetForegroundWindow from a background process unless there was input just before.</summary>
    public static void BringToFront(CommandOptions options)
    {
        var window = WindowInfo.Select(options).Handle;
        if (NativeMethods.GetForegroundWindow() != window)
        {
            // Alt is released at once so that it does not open a menu
            NativeMethods.KeyboardEvent(NativeMethods.VkMenu, 0, 0, 0);
            NativeMethods.KeyboardEvent(NativeMethods.VkMenu, 0, NativeMethods.KeyEventKeyUp, 0);
            NativeMethods.SetForegroundWindow(window);
            Thread.Sleep(300);
        }

        if (NativeMethods.GetForegroundWindow() != window)
        {
            BringToFrontSharingInput(window);
            Thread.Sleep(300);
        }

        if (NativeMethods.GetForegroundWindow() != window)
        {
            throw new InvalidOperationException("Windows did not let the window come to the front");
        }

        Console.WriteLine("front");
    }

    /// <summary>lParam of a key release.</summary>
    private const nint KeyUp = unchecked((int)0xC0000001);

    /// <summary>A thread that shares its input queue with the foreground window may hand the foreground over.</summary>
    private static void BringToFrontSharingInput(nint window)
    {
        var current = NativeMethods.GetCurrentThreadId();
        var foreground = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
        NativeMethods.AttachThreadInput(current, foreground, true);
        try
        {
            NativeMethods.BringWindowToTop(window);
            NativeMethods.SetForegroundWindow(window);
        }
        finally
        {
            NativeMethods.AttachThreadInput(current, foreground, false);
        }
    }

    private static nint FocusedWindow(nint window)
    {
        var info = new NativeMethods.GuiThreadInfo { Size = Marshal.SizeOf<NativeMethods.GuiThreadInfo>() };
        var thread = NativeMethods.GetWindowThreadProcessId(window, out _);
        return NativeMethods.GetGUIThreadInfo(thread, ref info) && info.FocusWindow != 0 ? info.FocusWindow : window;
    }
}
