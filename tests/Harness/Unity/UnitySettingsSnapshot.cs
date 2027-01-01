namespace RealtimeDebugger.Tests.Harness.Unity;

/// <summary>
/// The contents of the settings files (<c>ProjectSettings/</c>, <c>Assets/Settings/</c>) before running Unity. After the run, whatever changed is restored to these contents.
/// </summary>
/// <remarks>
/// The Editor in batchmode (building the Player, PlayMode tests) rewrites by itself settings files that are managed in git
/// (such as the record of URP shader stripping, and the batching of build targets). They are by-products of the build, so they are restored to keep them out of commits.
/// They are restored not to HEAD but to the contents just before the start, so edits that a person has not committed yet remain.
/// </remarks>
internal sealed class UnitySettingsSnapshot
{
    private static readonly string[] SettingsDirectories = ["ProjectSettings", Path.Combine("Assets", "Settings")];

    private readonly string _projectDirectory;
    private readonly Dictionary<string, byte[]> _contents;

    private UnitySettingsSnapshot(string projectDirectory, Dictionary<string, byte[]> contents)
    {
        _projectDirectory = projectDirectory;
        _contents = contents;
    }

    public static UnitySettingsSnapshot Capture(string projectDirectory)
        => new(projectDirectory, EnumerateSettingsFiles(projectDirectory).ToDictionary(path => path, File.ReadAllBytes, StringComparer.OrdinalIgnoreCase));

    /// <summary>Writes changed files back to their contents just before the start, and deletes newly created files. Returns the files touched (paths relative to the project).</summary>
    /// <remarks>Call after the Unity process has exited (while it is running, files written back are overwritten).</remarks>
    public IReadOnlyList<string> Restore()
    {
        var touched = new List<string>();
        foreach (var path in EnumerateSettingsFiles(_projectDirectory))
        {
            if (!_contents.TryGetValue(path, out var before))
            {
                File.Delete(path);
                touched.Add(Path.GetRelativePath(_projectDirectory, path));
            }
            else if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(before))
            {
                File.WriteAllBytes(path, before);
                touched.Add(Path.GetRelativePath(_projectDirectory, path));
            }
        }

        foreach (var (path, before) in _contents)
        {
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path, before);
                touched.Add(Path.GetRelativePath(_projectDirectory, path));
            }
        }

        return touched;
    }

    private static IEnumerable<string> EnumerateSettingsFiles(string projectDirectory)
        => SettingsDirectories
            .Select(directory => Path.Combine(projectDirectory, directory))
            .Where(Directory.Exists)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories));
}
