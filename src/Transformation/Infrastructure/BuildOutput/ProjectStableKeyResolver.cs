namespace RealtimeDebugger.Transformation.Infrastructure.BuildOutput;

/// <summary>Resolves the stable key of a project (project path relative to the `.rtd/` root) at build time.</summary>
/// <remarks>Returns "." if the project is the root itself, and an empty string representing no configuration if there is no `.rtd/`.</remarks>
internal static class ProjectStableKeyResolver
{
    private const string RtdMarkerDirectoryName = ".rtd";

    /// <summary>Adds one segment to the key of the directory. When multiple assemblies have the same directory, as in Unity, they are distinguished by assembly name.</summary>
    public static string Resolve(string projectAbsolutePath, string? suffix)
    {
        var key = Resolve(projectAbsolutePath);
        if (string.IsNullOrEmpty(suffix) || key.Length == 0)
        {
            return key;
        }

        if (suffix.Contains('/') || suffix.Contains('\\') || suffix is "." or "..")
        {
            throw new ArgumentException($"The stable key suffix must be a single path segment: {suffix}", nameof(suffix));
        }

        return key == "." ? suffix : $"{key}/{suffix}";
    }

    public static string Resolve(string projectAbsolutePath)
    {
        var projectDir = ResolveActualDirectory(Path.GetFullPath(projectAbsolutePath));
        for (var dir = projectDir; dir != null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, RtdMarkerDirectoryName)))
            {
                var relative = Path.GetRelativePath(dir.FullName, projectDir.FullName);
                return relative.Replace('\\', '/');
            }
        }

        return string.Empty;
    }

    private static DirectoryInfo ResolveActualDirectory(string fullPath)
    {
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Project directory was not found: {fullPath}");
        }

        var rootPath = Path.GetPathRoot(fullPath)
            ?? throw new ArgumentException($"Project path has no root: {fullPath}", nameof(fullPath));
        var current = new DirectoryInfo(rootPath);
        var relativePath = Path.GetRelativePath(rootPath, fullPath);
        if (relativePath == ".")
        {
            return current;
        }

        foreach (var requestedName in relativePath.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var entries = current.EnumerateDirectories().ToArray();
            var actualEntry = entries.FirstOrDefault(
                entry => string.Equals(entry.Name, requestedName, StringComparison.Ordinal));

            // On a case-insensitive filesystem, only spellings for which Directory.Exists is true are looked up again as the actual directory entry.
            // Wrong casing on a case-sensitive filesystem does not come here and becomes a DirectoryNotFoundException.
            if (actualEntry == null && Directory.Exists(Path.Combine(current.FullName, requestedName)))
            {
                actualEntry = entries.FirstOrDefault(
                    entry => string.Equals(entry.Name, requestedName, StringComparison.OrdinalIgnoreCase));
            }

            current = actualEntry
                ?? throw new DirectoryNotFoundException($"Project directory was not found: {fullPath}");
        }

        return current;
    }
}
