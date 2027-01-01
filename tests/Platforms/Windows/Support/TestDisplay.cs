using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RealtimeDebugger.Tests.Platforms.Windows.Support;

/// <summary>The monitor for the windows that real-machine tests open. Avoids the primary by default, so as not to take over the screen being worked on.</summary>
/// <remarks>
/// Given an index into <see cref="Screen.AllScreens"/> in the environment variable `RTD_TEST_DISPLAY`, windows are shown on that monitor.
/// If it is not given, not a number or out of range, the first non-primary is used; if there is no non-primary, the primary.
/// </remarks>
internal static class TestDisplay
{
    /// <summary>The index in <see cref="Screen.AllScreens"/> of the monitor to show windows on. This value is also passed to the debuggee the manual check starts.</summary>
    public static int Index { get; } = ResolveIndex();

    /// <summary>The rectangle of the whole monitor.</summary>
    public static Rectangle Bounds => Screen.AllScreens[Index].Bounds;

    /// <summary>The top-left coordinates that place a window of the given size at the center of this monitor (used together with <see cref="FormStartPosition.Manual"/>).</summary>
    public static Point CenterFor(Size size)
    {
        var area = Screen.AllScreens[Index].WorkingArea;
        return new Point(area.X + ((area.Width - size.Width) / 2), area.Y + ((area.Height - size.Height) / 2));
    }

    /// <summary>Whether the session of this process is shown on a screen (connected). DWM does not compose a disconnected session, and no frames reach the capture.</summary>
    public static bool IsSessionShown()
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, WtsConnectState, out var buffer, out _))
        {
            return true;
        }

        try
        {
            return Marshal.ReadInt32(buffer) == WtsActive;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private const int CurrentSession = -1;
    private const int WtsConnectState = 8;
    private const int WtsActive = 0;

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformationW(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    private static int ResolveIndex()
    {
        var screens = Screen.AllScreens;
        if (int.TryParse(Environment.GetEnvironmentVariable("RTD_TEST_DISPLAY"), out var requested)
            && requested >= 0
            && requested < screens.Length)
        {
            return requested;
        }

        var nonPrimary = Array.FindIndex(screens, screen => !screen.Primary);
        if (nonPrimary >= 0)
        {
            return nonPrimary;
        }

        var primary = Array.FindIndex(screens, screen => screen.Primary);
        return primary >= 0 ? primary : 0;
    }
}
