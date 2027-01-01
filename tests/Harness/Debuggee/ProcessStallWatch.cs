using System.Diagnostics;
using System.Globalization;

namespace RealtimeDebugger.Tests.Harness.Debuggee;

/// <summary>
/// Measures and records that the test process stalled (whether the whole process paused or the thread pool was starved).
/// </summary>
/// <remarks>
/// In CI, the asynchronous work of a test process with the debugger inside was once delayed by several seconds all together, and waits timed out (cause unknown).
/// Never fails a test (failing on a wall-clock threshold would be flaky in heavily loaded runs). Leaves only the facts.
/// A dedicated thread that does not use the pool measures, so it can write even while the pool is starved. How to tell them apart:
/// the dedicated thread itself woke late = the whole process paused (or got no CPU). Only the work queued to the pool is late = pool starvation.
/// Records to the environment variable <c>RTD_STALL_LOG</c> (passed by <c>dotnet dev.cs test</c> per test project; if absent, no file is written) and
/// to all diagnostics buffers (appears in the raw text of a failed test, with the time in the same format as the debugger log).
/// </remarks>
internal static class ProcessStallWatch
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(250);

    /// <summary>A delay of this length or more is recorded as a stall.</summary>
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(1);

    private static readonly string? LogPath = Environment.GetEnvironmentVariable("RTD_STALL_LOG");

    private static int _started;

    /// <summary>Starts only once per process (may be called any number of times). There is no way to stop it (it is a background thread and ends with the process).</summary>
    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        new Thread(Run) { IsBackground = true, Name = "rtd-stall-watch" }.Start();
    }

    private static void Run()
    {
        PoolProbe? probe = null;
        var pendingReported = false;
        var lastWoke = Stopwatch.GetTimestamp();

        while (true)
        {
            // Not polling for a condition, but the measuring interval itself (wakes the dedicated thread at a fixed interval)
            Thread.Sleep(Interval);

            var now = Stopwatch.GetTimestamp();
            var late = Stopwatch.GetElapsedTime(lastWoke, now) - Interval;
            lastWoke = now;
            if (late >= Threshold)
            {
                Report(late, "watch thread woke late (the process was paused or got no CPU)");
            }

            if (probe is { RanAt: not 0 })
            {
                var delay = Stopwatch.GetElapsedTime(probe.QueuedAt, probe.RanAt);
                if (delay >= Threshold)
                {
                    Report(delay, "thread pool work item ran late");
                }

                probe = null;
            }
            else if (probe is not null && !pendingReported && Stopwatch.GetElapsedTime(probe.QueuedAt, now) >= Threshold)
            {
                // Write to the diagnostics during the stall (waiting for the work to finish would make the time in the raw text the end of the stall).
                // Write only the one line at the finish to the file (so that one stall is not counted as 2)
                Report(Stopwatch.GetElapsedTime(probe.QueuedAt, now), "thread pool work item still pending", toFile: false);
                pendingReported = true;
            }

            if (probe is null)
            {
                probe = new PoolProbe();
                pendingReported = false;
                ThreadPool.UnsafeQueueUserWorkItem(static state => state.RanAt = Stopwatch.GetTimestamp(), probe, preferLocal: false);
            }
        }
    }

    private static void Report(TimeSpan length, string what, bool toFile = true)
    {
        ThreadPool.GetMinThreads(out var minWorkers, out _);
        var pool = $"pool threads={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount} min={minWorkers} cpus={Environment.ProcessorCount}";
        var seconds = length.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture);
        var at = TimeProvider.System.GetLocalNow().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

        IntegrationDiagnostics.WriteToAll("Stall", $"{at} {what}: {seconds}s ({pool})");

        if (LogPath is null || !toFile)
        {
            return;
        }

        try
        {
            // One line is "1.2s<TAB>time<TAB>what<TAB>state of the pool". This thread is the only writer
            File.AppendAllText(LogPath, $"{seconds}s\t{at}\t{what}\t{pool}{Environment.NewLine}");
        }
        catch (IOException)
        {
            // Keep measuring even if recording fails (it is already written to the diagnostics buffers)
        }
    }

    private sealed class PoolProbe
    {
        private long _ranAt;

        public long QueuedAt { get; } = Stopwatch.GetTimestamp();

        /// <summary>Written by a pool thread and read by the dedicated thread. 0 until it runs.</summary>
        public long RanAt
        {
            get => Volatile.Read(ref _ranAt);
            set => Volatile.Write(ref _ranAt, value);
        }
    }
}
