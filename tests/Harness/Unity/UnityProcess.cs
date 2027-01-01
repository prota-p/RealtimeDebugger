using System.Diagnostics;
using System.Text;

namespace RealtimeDebugger.Tests.Harness.Unity;

/// <summary>One process of a started Unity (Editor, Player). Picks up the reason of a failure from both the log file and the standard output.</summary>
/// <remarks>
/// Even with <c>-logFile</c>, the batchmode of Unity outputs the reason for stopping before startup (such as a project lock) only to the standard output.
/// Unless the output is captured, only the exit code remains in the log.
/// </remarks>
internal sealed class UnityProcess : IDisposable
{
    private const string ProjectLockedMessage = "another Unity instance is running with this project open";

    private readonly Process _process;
    private readonly StringBuilder _console = new();
    private readonly UnitySettingsSnapshot? _settings;

    private UnityProcess(Process process, string logPath, UnitySettingsSnapshot? settings)
    {
        _process = process;
        LogPath = logPath;
        _settings = settings;
    }

    public string LogPath { get; }

    public int Id => _process.Id;

    public bool HasExited => _process.HasExited;

    /// <param name="restoreSettingsOf">The directory of the Unity project. When passed, the settings files are restored after the exit to their contents just before the start (for running the Editor).</param>
    public static UnityProcess Start(
        string executablePath,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        string logPath,
        string? restoreSettingsOf = null)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
        };
        foreach (var argument in (string[])["-logFile", logPath, .. arguments])
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        // If the log of the previous run remains, its mark (play start) or reason would be mistaken for that of this run
        File.Delete(logPath);

        var settings = restoreSettingsOf == null ? null : UnitySettingsSnapshot.Capture(restoreSettingsOf);
        var process = new UnityProcess(new Process { StartInfo = startInfo }, logPath, settings);
        process._process.OutputDataReceived += (_, e) => process.AppendConsole(e.Data);
        process._process.ErrorDataReceived += (_, e) => process.AppendConsole(e.Data);
        process._process.Start();
        process._process.BeginOutputReadLine();
        process._process.BeginErrorReadLine();
        return process;
    }

    /// <summary>Reads the log while Unity is writing it (opens it shared with the writer). Empty if it does not exist yet.</summary>
    public string ReadLog()
    {
        if (!File.Exists(LogPath))
        {
            return string.Empty;
        }

        using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Waits for the exit. When the limit is exceeded, stops it and throws (with the location of the log).</summary>
    public async Task WaitForExitAsync(TimeSpan timeout, string what, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await _process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Kill();
            throw new TimeoutException($"Unity did not finish {what} within {timeout}. Log: {LogPath}");
        }
    }

    /// <summary>Throws on an abnormal exit. When a lock stopped it, gives that reason; otherwise, the location of the log.</summary>
    public void ThrowIfFailed(string what)
    {
        if (_process.ExitCode == 0)
        {
            return;
        }

        string console;
        lock (_console)
        {
            console = _console.ToString();
        }

        if ((console + ReadLog()).Contains(ProjectLockedMessage, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Unity refused to open the project because another Unity instance has it open. Close the Editor and run again.");
        }

        throw new InvalidOperationException($"Unity failed {what} (exit code {_process.ExitCode}). Log: {LogPath}");
    }

    public void Kill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit();
            }
        }
        catch (InvalidOperationException)
        {
            // It had already exited
        }
    }

    /// <summary>Stops it (including after an abnormal exit or a timeout), then restores the settings files to their contents just before the start.</summary>
    public void Dispose()
    {
        Kill();
        _process.Dispose();

        if (_settings?.Restore() is { Count: > 0 } restored)
        {
            Console.WriteLine($"restored Unity settings changed by the run: {string.Join(", ", restored)}");
        }
    }

    private void AppendConsole(string? line)
    {
        if (line == null)
        {
            return;
        }

        lock (_console)
        {
            _console.AppendLine(line);
        }
    }
}
