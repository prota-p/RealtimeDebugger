namespace RealtimeDebugger.Tests.Architecture.Governance.Docs;

/// <summary>File tree that the document rules read. Paths are relative to the repository root, separated by <c>/</c>.</summary>
/// <remarks>Keeps the rules from being tied to the disk. Self-tests run the same rules on an in-memory tree.</remarks>
public sealed class DocumentTree
{
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<string, string> _read;

    private DocumentTree(Func<string, bool> fileExists, Func<string, bool> directoryExists, Func<string, string> read)
    {
        _fileExists = fileExists;
        _directoryExists = directoryExists;
        _read = read;
    }

    /// <summary>
    /// Tree in which only the passed files (relative to the root) exist. A file that was not passed (one git ignores) is treated as absent even if it is on disk
    /// (stops a reference to a file that exists only locally from passing only locally).
    /// </summary>
    public static DocumentTree OnDisk(string repositoryRoot, IReadOnlyCollection<string> files)
    {
        var known = files.ToHashSet(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in known)
        {
            for (var slash = file.LastIndexOf('/'); slash > 0; slash = file.LastIndexOf('/', slash - 1))
            {
                if (!folders.Add(file[..slash]))
                    break;
            }
        }

        return new(known.Contains, path => folders.Contains(path.TrimEnd('/')), path => File.ReadAllText(Path.Combine(repositoryRoot, path)));
    }

    public static DocumentTree InMemory(IReadOnlyDictionary<string, string> files) => new(
        files.ContainsKey,
        path => files.Keys.Any(file => file.StartsWith(path.TrimEnd('/') + "/", StringComparison.Ordinal)),
        path => files[path]);

    public bool FileExists(string path) => _fileExists(path);

    /// <summary>Whether it exists as a file or a folder (a link can also point to a folder).</summary>
    public bool Exists(string path) => path.Length == 0 || _fileExists(path) || _directoryExists(path);

    public string Read(string path) => _read(path);
}
