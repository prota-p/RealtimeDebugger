using System.Diagnostics;

namespace RealtimeDebugger.DevCli.Test;

/// <summary>
/// Creates conditions close to a slow CI runner only while the tests run (<c>--cores</c> and <c>--load</c>). For reproducing locally the flakiness that comes from assuming timing or order.
/// </summary>
/// <remarks>
/// The CPU restriction is applied to DevCli itself. The test processes and their children (debuggee, browser) inherit the parent's restriction at startup (Windows, Linux).
/// The load is threads that spin on the same CPUs and compete with the tests for the CPU. It is applied after the build and removed at the end.
/// </remarks>
internal sealed class TestPressure : IDisposable
{
    private readonly IntPtr? _originalAffinity;
    private readonly List<Thread> _spinners = [];
    private volatile bool _stopped;

    private TestPressure(IntPtr? originalAffinity) => _originalAffinity = originalAffinity;

    /// <summary>If it cannot be applied, writes the reason to standard error and returns null (macOS has no CPU restriction).</summary>
    public static TestPressure? Apply(int? cores, int load)
    {
        IntPtr? original = null;
        if (cores is { } count)
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            {
                Console.Error.WriteLine("--cores is supported on Windows and Linux only");
                return null;
            }

            var usable = Math.Min(count, Environment.ProcessorCount);
            using var self = Process.GetCurrentProcess();
            original = self.ProcessorAffinity;
            self.ProcessorAffinity = (IntPtr)((1L << usable) - 1);
            Console.WriteLine($"  cores: {usable} of {Environment.ProcessorCount}");
        }

        var pressure = new TestPressure(original);
        for (var i = 0; i < load; i++)
        {
            var spinner = new Thread(pressure.Spin) { IsBackground = true, Name = $"test-load-{i}" };
            pressure._spinners.Add(spinner);
            spinner.Start();
        }

        if (load > 0)
        {
            Console.WriteLine($"  load: {load} spinning threads");
        }

        return pressure;
    }

    public void Dispose()
    {
        _stopped = true;
        foreach (var spinner in _spinners)
        {
            spinner.Join();
        }

        if (_originalAffinity is { } original && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()))
        {
            using var self = Process.GetCurrentProcess();
            self.ProcessorAffinity = original;
        }
    }

    private void Spin()
    {
        while (!_stopped)
        {
            Thread.SpinWait(1000);
        }
    }
}
