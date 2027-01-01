using System.Diagnostics;
using System.Runtime.InteropServices;
using RealtimeDebugger.Tests.Harness.Debuggee;

namespace RealtimeDebugger.DevCli.Supervision;

/// <summary>
/// Supervisor that keeps running in the foreground. Drains the output of the processes it started into files, and closes all of them with their whole trees on Ctrl+C (including closing the window and SIGTERM).
/// When all the primaries (such as the debugger) have exited, it also closes the rest and exits.
/// </summary>
/// <remarks>
/// Itself and what it started are kept in <see cref="ProcessRecords"/>. The next start and the stop instruction (<see cref="CloseRecorded"/>) close
/// what was left behind by a forced termination or the like.
/// </remarks>
internal sealed class Supervisor : IAsyncDisposable
{
    private readonly ProcessRecords _records;
    private readonly CancellationTokenSource _stopRequested = new();
    private readonly List<PosixSignalRegistration> _signals = [];
    private readonly Lock _gate = new();
    private readonly List<LoggedProcess> _children = [];
    private bool _closed;

    public Supervisor(string stateDirectory)
    {
        _records = new ProcessRecords(stateDirectory);
        using (var self = Process.GetCurrentProcess())
        {
            _records.Add(ProcessRecords.SupervisorRole, self);
        }

        // Children are started without a window (console), so only the supervisor receives Ctrl+C. This is the single place that does the closing.
        // For closing the window (SIGHUP) and SIGTERM, the OS terminates the process when the handler returns, so finish closing inside the handler.
        foreach (var signal in (PosixSignal[])[PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGTERM, PosixSignal.SIGHUP])
        {
            _signals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                CloseChildren();
                _stopRequested.Cancel();
            }));
        }
    }

    /// <summary>Canceled when a stop instruction (such as Ctrl+C) is received.</summary>
    public CancellationToken StopRequested => _stopRequested.Token;

    /// <summary>Closes the previous supervisor and what it started (does nothing if there are none).</summary>
    public static void CloseRecorded(string stateDirectory) => ProcessRecords.CloseRecorded(stateDirectory);

    /// <summary>Closes only those with the given roles among what the running supervisor started.</summary>
    public static void CloseRecordedRoles(string stateDirectory, params string[] roles) => ProcessRecords.CloseRoles(stateDirectory, roles);

    /// <summary>Whether the previous supervisor is still running.</summary>
    public static bool IsRunning(string stateDirectory) => ProcessRecords.IsSupervisorAlive(stateDirectory);

    /// <summary>Starts a process without a window and drains standard output and standard error into <paramref name="logPath"/>.</summary>
    public LoggedProcess Start(string role, ProcessStartInfo startInfo, string logPath)
    {
        lock (_gate)
        {
            if (_closed)
            {
                throw new OperationCanceledException(StopRequested);
            }

            var child = LoggedProcess.Start(role, startInfo, logPath);
            _children.Add(child);
            _records.Add(role, child.Process);
            return child;
        }
    }

    /// <summary>Waits for a stop instruction or until all the primaries exit. When the primaries exit by themselves, returns the last exit code.</summary>
    public async Task<int> RunUntilStoppedAsync(params LoggedProcess[] primaries)
    {
        try
        {
            var exitCode = 0;
            foreach (var primary in primaries)
            {
                exitCode = await primary.WaitForExitAsync(StopRequested);
                Console.WriteLine($"== {primary.Name} exited with code {exitCode} (log: {primary.LogPath})");
            }

            return exitCode;
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("== stopped");
            return 0;
        }
    }

    public async ValueTask DisposeAsync()
    {
        CloseChildren();
        foreach (var signal in _signals)
        {
            signal.Dispose();
        }

        List<LoggedProcess> children;
        lock (_gate)
        {
            children = [.. _children];
        }

        foreach (var child in children)
        {
            await child.DisposeAsync();
        }

        _records.Delete();
        _stopRequested.Dispose();
    }

    private void CloseChildren()
    {
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            // Close from what was started last (debuggee, browser). If the debugger is closed first, the debuggee litters its output with connection drops.
            for (var i = _children.Count - 1; i >= 0; i--)
            {
                _children[i].Close();
            }
        }
    }
}
