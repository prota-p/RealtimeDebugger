namespace RealtimeDebugger.Tests.Architecture.Governance.Core;

public static class SourceScan
{
    public static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (dir.EnumerateFiles("*.slnx").Any())
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("The repository root (the directory that contains *.slnx) was not found");
    }

    /// <summary>Enumerates the C# sources under the given directory, excluding build output (under bin / obj).</summary>
    public static IEnumerable<string> EnumerateSourceFiles(string root) =>
        EnumerateFiles(root, "*.cs");

    /// <summary>Enumerates the files under the given directory, excluding build output (under bin / obj).</summary>
    /// <param name="searchPattern">Pattern such as `*.css`. An entry point for rules that target something other than C#.</param>
    public static IEnumerable<string> EnumerateFiles(string root, string searchPattern) =>
        Directory.EnumerateFiles(root, searchPattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
}
