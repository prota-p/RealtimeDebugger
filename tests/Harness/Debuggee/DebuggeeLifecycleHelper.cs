namespace RealtimeDebugger.Tests.Harness.Debuggee;

internal static class DebuggeeLifecycleHelper
{
    public static async Task<DebuggeeProcessHandle> StartAndWaitForReadyAsync(
        string projectPath = TestConstants.WorkloadAppProjectPath)
    {
        var handle = DebuggeeProcessUtil.StartDebugee(projectPath);

        await handle.WaitForOutputContainsAsync(TestConstants.DebugeeOutput.ProcessRegistrationSent);

        return handle;
    }

    public static async Task ShutdownGracefullyAsync(DebuggeeProcessHandle handle)
    {
        await handle.SendLineAsync(TestConstants.DebugeeCommands.Exit);
        handle.CloseInput();

        await TestWait.UntilAsync(
            () => handle.ExitCode is not null,
            $"debuggee process {handle.ProcessId} exited");
    }

    public static async Task ShutdownGracefullyAsync(params DebuggeeProcessHandle[] handles)
    {
        foreach (var handle in handles)
        {
            await handle.SendLineAsync(TestConstants.DebugeeCommands.Exit);
            handle.CloseInput();
        }

        await TestWait.UntilAsync(
            () => string.Join(", ", handles.Where(h => h.ExitCode is null).Select(h => h.ProcessId)),
            running => running.Length == 0,
            "all debuggee processes exited (last observed = still running pids)");
    }

    public static async Task SendTraceCommandsUntilCancelledAsync(
        DebuggeeProcessHandle handle,
        CancellationToken cancellationToken)
        => await SendCommandsUntilCancelledAsync(handle, TestConstants.DebugeeCommands.Trace, cancellationToken);

    /// <summary>
    /// Keeps sending the command until stopped. This is input to keep the activity from breaking off, not a wait
    /// (wait for facts that become true while sending through an entry point such as <see cref="TestWait"/>).
    /// </summary>
    public static async Task SendCommandsUntilCancelledAsync(
        DebuggeeProcessHandle handle,
        string command,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await handle.SendLineAsync(command);
                await Task.Delay(TestTimeouts.CommandInterval, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
