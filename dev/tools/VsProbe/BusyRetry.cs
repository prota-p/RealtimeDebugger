using System.Runtime.InteropServices;

namespace RealtimeDebugger.VsProbe;

/// <summary>Repeats an action while Visual Studio is busy and rejects calls. A rejected call was not executed, but the calls before it in the same action were.</summary>
internal static class BusyRetry
{
    private const uint CallRejected = 0x80010001;
    private const uint RetryLater = 0x8001010A;
    private const int MaxAttempts = 40;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    public static void Run(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (IsRejection(ex))
            {
                if (attempt == MaxAttempts)
                {
                    throw new TimeoutException($"Visual Studio stayed busy for {(Interval * MaxAttempts).TotalSeconds} s", ex);
                }

                Thread.Sleep(Interval);
            }
        }
    }

    private static bool IsRejection(Exception exception) => exception switch
    {
        COMException => (uint)exception.HResult is CallRejected or RetryLater,

        // When the lookup of a member name is rejected, late binding reports a missing member and keeps the code only in the message
        MissingMemberException => exception.Message.Contains($"0x{CallRejected:X8}", StringComparison.OrdinalIgnoreCase)
            || exception.Message.Contains($"0x{RetryLater:X8}", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };
}
