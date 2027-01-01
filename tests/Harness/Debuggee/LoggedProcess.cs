using System.Diagnostics;
using System.Text;

namespace RealtimeDebugger.Tests.Harness.Debuggee;

/// <summary>
/// A child process started without a window. Writes the standard output and standard error to one log file, line by line.
/// Used by the supervisor of the development entry point (DevCli) and by the tests that call the entry point.
/// </summary>
/// <remarks>
/// The exit is received through Exited, and the end of reading the output (EOF of the pipes) is waited for with a limit. If there is a grandchild outside the tree that inherited the write end
/// (such as the compiler server left by a build, or a debugger started by the supervisor), EOF never comes and <see cref="Process.WaitForExitAsync"/> does not return.
/// </remarks>
public sealed class LoggedProcess : IAsyncDisposable
{
    private static readonly TimeSpan DrainLimit = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly StreamWriter _log;
    private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<(Func<string, bool> Predicate, TaskCompletionSource<string> Found)> _lineWaiters = [];
    private bool _logClosed;

    private LoggedProcess(string name, Process process, string logPath, StreamWriter log)
    {
        Name = name;
        Process = process;
        LogPath = logPath;
        _log = log;
    }

    /// <summary>The name shown in logs (for the supervisor, the role).</summary>
    public string Name { get; }

    public Process Process { get; }

    public string LogPath { get; }

    public static LoggedProcess Start(string name, ProcessStartInfo startInfo, string logPath)
    {
        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;

        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        // Open it shared with readers, so that a person can follow it with tail.
        var log = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var logged = new LoggedProcess(name, process, logPath, log);
        process.OutputDataReceived += (_, e) => logged.WriteLine(e.Data);
        process.ErrorDataReceived += (_, e) => logged.WriteLine(e.Data);
        process.Exited += (_, _) => logged._exited.TrySetResult();

        try
        {
            process.Start();
        }
        catch
        {
            log.Dispose();
            process.Dispose();
            throw;
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return logged;
    }

    /// <summary>Reads a log file that the writer still has open, split into lines.</summary>
    public static string[] ReadLines(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd().Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
    }

    /// <summary>Waits until it exits, finishes reading the output (with a limit), and returns the exit code.</summary>
    public async Task<int> WaitForExitAsync(CancellationToken cancellationToken)
    {
        await _exited.Task.WaitAsync(cancellationToken);
        await DrainAsync();
        return Process.ExitCode;
    }

    /// <summary>Waits until a line that meets the condition appears and returns it (returns at once if it has already appeared). If the process exits first, throws with the reason and the location of the log.</summary>
    public async Task<string> WaitForLineAsync(Func<string, bool> predicate, CancellationToken cancellationToken)
    {
        var found = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _lineWaiters.Add((predicate, found));
        }

        // Lines written before the wait started
        if (ReadLines(LogPath).FirstOrDefault(predicate) is { } written)
        {
            found.TrySetResult(written);
        }

        var exited = WaitForExitAsync(cancellationToken);
        if (await Task.WhenAny(found.Task, exited) == found.Task)
        {
            return await found.Task;
        }

        await exited;
        throw new InvalidOperationException($"{Name} exited with code {Process.ExitCode} before the expected line (log: {LogPath})");
    }

    /// <summary>Closes the whole tree (does nothing if it has already exited).</summary>
    public void Close()
    {
        try
        {
            if (!Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // It exited by itself while being closed.
        }
    }

    public async ValueTask DisposeAsync()
    {
        Close();
        await DrainAsync();
        lock (_gate)
        {
            _logClosed = true;
            _log.Dispose();
        }

        Process.Dispose();
    }

    private async Task DrainAsync()
    {
        using var timeout = new CancellationTokenSource(DrainLimit);
        try
        {
            await Process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // A grandchild that inherited the write end remains. What has been read is enough.
        }
    }

    private void WriteLine(string? line)
    {
        if (line is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_logClosed)
            {
                return;
            }

            _log.WriteLine(line);
            for (var i = _lineWaiters.Count - 1; i >= 0; i--)
            {
                if (_lineWaiters[i].Predicate(line))
                {
                    _lineWaiters[i].Found.TrySetResult(line);
                    _lineWaiters.RemoveAt(i);
                }
            }
        }
    }
}
