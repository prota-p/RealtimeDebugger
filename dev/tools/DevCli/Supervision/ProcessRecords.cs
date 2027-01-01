using System.Diagnostics;
using System.Globalization;

namespace RealtimeDebugger.DevCli.Supervision;

/// <summary>
/// Records of the supervisor and the processes it started (<c>processes.tsv</c> in the state folder; 1 line = role, PID, start time).
/// If the supervisor is killed, what it started loses its parent and drops out of the tree (closing the whole tree does not reach it), so each one is recorded.
/// </summary>
/// <remarks>
/// Only processes whose PID and start time both match are closed. PIDs are reused, so closing by PID alone would kill unrelated processes.
/// Never close by name (it would also kill the browser in everyday use and the other debugger of self-observation).
/// </remarks>
internal sealed class ProcessRecords(string stateDirectory)
{
    public const string SupervisorRole = "supervisor";

    private const string FileName = "processes.tsv";

    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];

    private string FilePath => Path.Combine(stateDirectory, FileName);

    public void Add(string role, Process process)
    {
        var line = string.Join('\t', role, process.Id.ToString(CultureInfo.InvariantCulture), StartTicks(process)?.ToString(CultureInfo.InvariantCulture) ?? "");
        lock (_gate)
        {
            _lines.Add(line);
            Directory.CreateDirectory(stateDirectory);
            File.WriteAllLines(FilePath, _lines);
        }
    }

    public void Delete()
    {
        lock (_gate)
        {
            File.Delete(FilePath);
        }
    }

    /// <summary>Closes the processes that the previous records point to, with their whole trees, and deletes the records. Outputs one line for each closed one.</summary>
    public static void CloseRecorded(string stateDirectory)
    {
        var path = Path.Combine(stateDirectory, FileName);
        if (!File.Exists(path))
        {
            return;
        }

        foreach (var record in Read(path))
        {
            if (TryOpen(record) is not { } process)
            {
                continue;
            }

            using (process)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(TimeSpan.FromSeconds(10));
                    Console.WriteLine($"  closed {record.Role} (pid {record.Pid})");
                }
                catch (InvalidOperationException)
                {
                    // It exited by itself while being closed.
                }
            }
        }

        File.Delete(path);
    }

    /// <summary>Closes only the recorded processes with the given roles, with their whole trees (the records are kept; the supervisor keeps supervising the rest).</summary>
    public static void CloseRoles(string stateDirectory, params string[] roles)
    {
        foreach (var record in Read(Path.Combine(stateDirectory, FileName)).Where(record => roles.Contains(record.Role)))
        {
            using var process = TryOpen(record);
            try
            {
                process?.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It exited by itself while being closed.
            }
        }
    }

    /// <summary>Whether the recorded supervisor (one that is not this process) is still running.</summary>
    public static bool IsSupervisorAlive(string stateDirectory)
    {
        var supervisor = Read(Path.Combine(stateDirectory, FileName)).FirstOrDefault(record => record.Role == SupervisorRole);
        using var process = supervisor is null ? null : TryOpen(supervisor);
        return process != null;
    }

    private static IEnumerable<Record> Read(string path)
    {
        if (!File.Exists(path))
        {
            yield break;
        }

        foreach (var line in File.ReadAllLines(path))
        {
            var fields = line.Split('\t');
            if (fields.Length == 3 && int.TryParse(fields[1], CultureInfo.InvariantCulture, out var pid) && pid != Environment.ProcessId)
            {
                yield return new Record(fields[0], pid, fields[2]);
            }
        }
    }

    /// <summary>The running process whose PID and start time both match the record. null if there is none.</summary>
    private static Process? TryOpen(Record record)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(record.Pid);
            if (!process.HasExited && StartTicks(process)?.ToString(CultureInfo.InvariantCulture) == record.StartTicks)
            {
                return process;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It has already exited (ArgumentException), or it is someone else's process and cannot be read. Neither is a target.
        }

        process?.Dispose();
        return null;
    }

    private sealed record Record(string Role, int Pid, string StartTicks);

    private static long? StartTicks(Process process)
    {
        try
        {
            return process.StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
