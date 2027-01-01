using System.Globalization;

namespace RealtimeDebugger.Hosts.App;

/// <summary>Places the debugger reads and writes (how `.rtd` is searched for, and the folder of the debugger's own logs).</summary>
/// <remarks>Covered by linking the source into the Unit tests, so it does not depend on other types of the host.</remarks>
internal static class DebuggerLocations
{
    /// <summary>Number of log files to keep (including the one newly created).</summary>
    public const int KeptLogFiles = 10;

    private const string LogFilePrefix = "debugger-";
    private const string LogFileExtension = ".log";

    /// <summary>
    /// Decides the directory that holds `.rtd`: one that has it, upward from the current directory, then upward from the folder of the exe.
    /// If there is none, the place where a new `.rtd` belongs. null if there is no such place. Nothing is created here.
    /// </summary>
    /// <remarks>
    /// The exe of a dotnet tool is in the tool folder, and there is no user's `.rtd` above it.
    /// A new one belongs only where a repository or a solution begins, because a `.rtd` covers everything below it (in a home folder, every repository there).
    /// </remarks>
    public static string? ChooseRtdRoot(string currentDirectory, string baseDirectory) =>
        FindAbove(currentDirectory, HasRtd) ?? FindAbove(baseDirectory, HasRtd)
        ?? FindAbove(currentDirectory, IsGitRoot) ?? (HasSolution(currentDirectory) ? currentDirectory : null);

    /// <summary>Folder of the debugger's own logs. One, regardless of how it was started.</summary>
    public static string LogDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeDebugger", "logs");

    /// <summary>Decides the log file of this startup, deletes old ones and keeps up to <see cref="KeptLogFiles"/>.</summary>
    /// <remarks>One file per startup, so that multiple debuggers running at the same time do not compete for one file.</remarks>
    public static string PrepareLogFile(string directory, DateTime now)
    {
        Directory.CreateDirectory(directory);
        var olderFirst = Directory.GetFiles(directory, LogFilePrefix + "*" + LogFileExtension)
            .Order(StringComparer.Ordinal)
            .ToList();
        foreach (var old in olderFirst.Take(Math.Max(0, olderFirst.Count - (KeptLogFiles - 1))))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // File of another running debugger
            }
        }

        var name = LogFilePrefix + now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + LogFileExtension;
        return Path.Combine(directory, name);
    }

    private static bool HasRtd(string directory) => Directory.Exists(Path.Combine(directory, ".rtd"));

    // In a worktree and in a submodule, `.git` is a file
    private static bool IsGitRoot(string directory) => Path.Exists(Path.Combine(directory, ".git"));

    private static bool HasSolution(string directory) =>
        Directory.EnumerateFiles(directory).Any(file => Path.GetExtension(file).ToLowerInvariant() is ".sln" or ".slnx");

    private static string? FindAbove(string start, Func<string, bool> matches)
    {
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
        {
            if (matches(dir.FullName))
            {
                return dir.FullName;
            }
        }

        return null;
    }
}
