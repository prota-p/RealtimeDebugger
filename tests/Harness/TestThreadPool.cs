using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.Tests.Harness;

/// <summary>
/// The lower bound of the thread pool of the test process.
/// </summary>
/// <remarks>
/// The processes of the integration tests and browser tests run collections in parallel and hold several debuggers inside at the same time.
/// The minimum number of pool threads is the number of CPUs (2 on the CI machines), and the pool is slow to add threads for the blocked ones
/// (it adds none while the CPUs are full). Meanwhile, the continuations of tests are delayed by seconds and reach the limit of the waits.
/// <see cref="ProcessStallWatch"/> measures the delay.
/// </remarks>
internal static class TestThreadPool
{
    /// <summary>The minimum number of worker threads. The value at which delays of pool work (1 second or more) stopped appearing with 2 CPUs.</summary>
    public const int MinWorkerThreads = 16;

    /// <summary>Raises the minimum of workers to <see cref="MinWorkerThreads"/> (does not change it if the current one is larger).</summary>
    public static void EnsureMinimum()
    {
        ThreadPool.GetMinThreads(out var workers, out var completionPorts);
        if (workers < MinWorkerThreads)
        {
            ThreadPool.SetMinThreads(MinWorkerThreads, completionPorts);
        }
    }
}
