using RealtimeDebugger.Observation.Infrastructure;

namespace RealtimeDebugger.Observation.Public;

/// <summary>Prepares the `.rtd/` directory at the start of a host.</summary>
public static class RtdDirectory
{
    /// <summary>Creates what is missing: the directory, its `.gitignore` (keeps all of the contents out of git), and the marker that turns on instrumentation. Files that exist are not touched.</summary>
    /// <param name="directoryPath">The absolute path of `.rtd/` (<see cref="RtdRootState.DirectoryPath"/>).</param>
    /// <remarks>An error of the file system is thrown to the caller.</remarks>
    public static RtdDirectoryPreparation Prepare(string directoryPath)
    {
        var created = !Directory.Exists(directoryPath);
        RtdGitIgnore.EnsureIn(directoryPath);
        return new RtdDirectoryPreparation(created, InstrumentationMarkerFile.EnsureIn(directoryPath));
    }
}

/// <summary>What <see cref="RtdDirectory.Prepare"/> had to create.</summary>
/// <param name="DirectoryCreated">The directory itself did not exist.</param>
/// <param name="WrittenMarkerPath">The path of the marker that was written. null if there was one already.</param>
public sealed record RtdDirectoryPreparation(bool DirectoryCreated, string? WrittenMarkerPath);
