using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>An in-memory fake of the Build Snapshot IO. Paths are matched ignoring case (the same feel as real IO on Windows).</summary>
internal sealed class FakeBuildSnapshotFileStore : IBuildSnapshotFileStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);

    public void SeedFile(string path, byte[] content)
    {
        lock (_gate)
        {
            _files[Path.GetFullPath(path)] = content;
        }
    }

    public void SeedTextFile(string path, string content) => SeedFile(path, Encoding.UTF8.GetBytes(content));

    public IReadOnlyDictionary<string, byte[]> Files
    {
        get { lock (_gate) { return new Dictionary<string, byte[]>(_files, StringComparer.OrdinalIgnoreCase); } }
    }

    public bool DirectoryExists(string directory)
    {
        var prefix = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        lock (_gate)
        {
            return _files.Keys.Any(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool FileExists(string filePath)
    {
        lock (_gate)
        {
            return _files.ContainsKey(Path.GetFullPath(filePath));
        }
    }

    public Task<SnapshotCopyResult> CopyDirectoryAsync(string sourceDirectory, string targetDirectory, CancellationToken cancellationToken)
    {
        var sourcePrefix = Path.GetFullPath(sourceDirectory) + Path.DirectorySeparatorChar;
        var targetPrefix = Path.GetFullPath(targetDirectory) + Path.DirectorySeparatorChar;
        lock (_gate)
        {
            var copies = _files
                .Where(file => file.Key.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (copies.Count == 0)
            {
                throw new DirectoryNotFoundException($"Fake source directory not found: {sourceDirectory}");
            }

            foreach (var (path, content) in copies)
            {
                _files[targetPrefix + path[sourcePrefix.Length..]] = content;
            }
        }

        return Task.FromResult(SnapshotCopyResult.Copied);
    }

    /// <summary>Extracts the zip and stores the files. The rules for entries (only names in the Map, no duplicates, inside the storage location) are the same as the real one; the limits on count and size are not checked.</summary>
    public Task<SnapshotCopyResult> ExtractArchiveAsync(
        byte[] archive,
        IReadOnlyDictionary<string, string> entryPaths,
        string targetDirectory,
        CancellationToken cancellationToken)
    {
        var extracted = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(archive), System.IO.Compression.ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                if (!entryPaths.TryGetValue(entry.FullName, out var relativePath)
                    || !ContainedPath.TryCombine(targetDirectory, relativePath, out var targetFile)
                    || extracted.ContainsKey(targetFile))
                {
                    return Task.FromResult(SnapshotCopyResult.Rejected($"Fake: entry not accepted: {entry.FullName}"));
                }

                using var content = new MemoryStream();
                entry.Open().CopyTo(content);
                extracted[Path.GetFullPath(targetFile)] = content.ToArray();
            }
        }
        catch (InvalidDataException ex)
        {
            return Task.FromResult(SnapshotCopyResult.Rejected($"Fake: broken zip: {ex.Message}"));
        }

        foreach (var (path, content) in extracted)
        {
            SeedFile(path, content);
        }

        return Task.FromResult(SnapshotCopyResult.Copied);
    }

    /// <summary>Makes writes fail (to create an import failure). When null, writes.</summary>
    public Exception? WriteFailure { get; set; }

    public Task WriteFileAtomicAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        if (WriteFailure is { } failure)
        {
            throw failure;
        }

        SeedTextFile(filePath, content);
        return Task.CompletedTask;
    }

    public ReadResult<byte[]> ReadFileBytes(string filePath)
    {
        lock (_gate)
        {
            _readPaths.Add(filePath);
        }

        return ContentOf(filePath) is { } content ? ReadResult<byte[]>.Read(content) : ReadResult<byte[]>.Missing;
    }

    private readonly List<string> _readPaths = [];

    /// <summary>The paths that the check tried to read (to verify that the disk is not read).</summary>
    public IReadOnlyList<string> ReadPaths
    {
        get { lock (_gate) { return [.. _readPaths]; } }
    }

    /// <summary>The content of a file that was seeded or written (null if absent). Tests verify what was written.</summary>
    public byte[]? ContentOf(string filePath)
    {
        lock (_gate)
        {
            return _files.TryGetValue(Path.GetFullPath(filePath), out var content) ? content : null;
        }
    }
}

/// <summary>Creates the source delivered by a registration (for tests).</summary>
internal static class DeliveredSourceSnapshots
{
    /// <summary>A registration that delivered relative path in the Map → source at the time, as a zip.</summary>
    public static DeliveredSourceSnapshot Of(IReadOnlyDictionary<string, string> sources)
        => new(RealtimeDebugger.Tests.Fixtures.Protocol.ProjectRegistrationMessages.Archive(sources), RealtimeDebugger.Observation.Domain.Models.Processes.BuildSnapshotMissingReason.Rejected);

    /// <summary>A registration of a build that did not embed the source.</summary>
    public static DeliveredSourceSnapshot NotEmbedded { get; } = new(null, RealtimeDebugger.Observation.Domain.Models.Processes.BuildSnapshotMissingReason.NoSourceSnapshot);
}

/// <summary>Assembles a BuildSnapshotStore for tests (fake IO and NullLogger by default).</summary>
internal static class BuildSnapshotStoreFactory
{
    public static BuildSnapshotStore Create(
        DebuggerHostOptions options,
        IBuildSnapshotFileStore? fileStore = null,
        TimeProvider? timeProvider = null)
        => new(
            NullLogger<BuildSnapshotStore>.Instance,
            options,
            fileStore ?? new FakeBuildSnapshotFileStore(),
            timeProvider ?? TimeProvider.System);
}
