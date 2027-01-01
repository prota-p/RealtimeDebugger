namespace RealtimeDebugger.Tests.Unit.Instrumentation.Support;

/// <summary>Starts a waiter that keeps waiting at the gate of a WaitPoint on a dedicated thread.</summary>
/// <remarks>
/// If it were started on the thread pool, its start would be delayed when parallel tests fill the pool (slow CI runners), and the wait until it enters the gate would exceed the limit.
/// </remarks>
internal static class BlockingWaiter
{
    public static Task Start(Action wait, CancellationToken ct) =>
        Task.Factory.StartNew(wait, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
