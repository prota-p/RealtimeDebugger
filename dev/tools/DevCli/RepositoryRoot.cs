namespace RealtimeDebugger.DevCli;

/// <summary>Root of the repository (the folder that contains <c>RealtimeDebugger.slnx</c>).</summary>
internal static class RepositoryRoot
{
    private const string SolutionFileName = "RealtimeDebugger.slnx";

    /// <summary>
    /// When started from dev.cs, the folder of dev.cs (the executable is in the SDK's cache, and the root cannot be reached from there);
    /// otherwise, searches upward from the current directory.
    /// </summary>
    public static string? Find()
    {
        if (AppContext.GetData("EntryPointFileDirectoryPath") is string entryDirectory && IsRoot(entryDirectory))
        {
            return entryDirectory;
        }

        for (var directory = new DirectoryInfo(Directory.GetCurrentDirectory()); directory != null; directory = directory.Parent)
        {
            if (IsRoot(directory.FullName))
            {
                return directory.FullName;
            }
        }

        return null;
    }

    private static bool IsRoot(string directory) => File.Exists(Path.Combine(directory, SolutionFileName));
}
