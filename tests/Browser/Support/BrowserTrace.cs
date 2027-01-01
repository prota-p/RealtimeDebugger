using System.Runtime.CompilerServices;
using RealtimeDebugger.Tests.Harness.Browser;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Browser.Support;

/// <summary>In real browser tests, waits on the screen while keeping hits flowing in the test debuggee.</summary>
internal static class BrowserTrace
{
    /// <summary>Waits until the expression meets the condition while continuing to send trace commands in the background, and returns the value that met it (sending continues to keep rows flowing and keep the heat; the application of the configuration has been waited for before sending starts).</summary>
    public static async Task<string?> SendTraceUntilAsync(
        CdpClient cdp,
        DebuggeeProcessHandle debuggee,
        string expression,
        Func<string?, bool> predicate,
        CancellationToken ct,
        [CallerFilePath] string callerFilePath = "",
        [CallerLineNumber] int callerLineNumber = 0)
    {
        using var traceCommands = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var traceCommandTask = DebuggeeLifecycleHelper.SendTraceCommandsUntilCancelledAsync(debuggee, traceCommands.Token);
        try
        {
            return await cdp.WaitForAsync(expression, predicate, ct, callerFilePath, callerLineNumber);
        }
        finally
        {
            await traceCommands.CancelAsync();
            await traceCommandTask;
        }
    }
}
