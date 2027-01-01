using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Public;
using System.IO.Compression;

namespace RealtimeDebugger.Observation.Infrastructure.Session;

internal sealed class PhysicalBuildSnapshotFileStore : IBuildSnapshotFileStore
{
    /// <summary>Limit on the number of files to copy or extract. A legitimate snapshot (the instrumented documents) has several thousand.</summary>
    public const int DefaultMaxFileCount = 50_000;

    /// <summary>Limit on the total size to copy or extract (1 GB). A legitimate snapshot is tens of MB.</summary>
    public const long DefaultMaxTotalBytes = 1L * 1024 * 1024 * 1024;

    // Reparse points (junctions, symlinks) are excluded from the enumeration and not descended into (nothing outside the folder is copied).
    // Hidden and system attributes are not excluded (as in the SearchOption version of the enumeration, the contents of the snapshot are copied as is).
    private static readonly EnumerationOptions SnapshotEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    private readonly int _maxFileCount;
    private readonly long _maxTotalBytes;

    public PhysicalBuildSnapshotFileStore()
        : this(DefaultMaxFileCount, DefaultMaxTotalBytes)
    {
    }

    /// <summary>Lowers the limits so that tests can produce the behavior when a limit is exceeded (without having to place a large number of files).</summary>
    internal PhysicalBuildSnapshotFileStore(int maxFileCount, long maxTotalBytes)
    {
        _maxFileCount = maxFileCount;
        _maxTotalBytes = maxTotalBytes;
    }

    public bool FileExists(string filePath) => File.Exists(filePath);

    public async Task<SnapshotCopyResult> ExtractArchiveAsync(
        byte[] archive,
        IReadOnlyDictionary<string, string> entryPaths,
        string targetDirectory,
        CancellationToken cancellationToken)
    {
        var tempDirectory = PrepareTemp(targetDirectory);
        try
        {
            if (await ExtractToAsync(archive, entryPaths, tempDirectory, cancellationToken).ConfigureAwait(false) is { } rejection)
            {
                Directory.Delete(tempDirectory, recursive: true);
                return SnapshotCopyResult.Rejected(rejection);
            }
        }
        catch
        {
            Directory.Delete(tempDirectory, recursive: true);
            throw;
        }

        ReplaceWithTemp(tempDirectory, targetDirectory);
        return SnapshotCopyResult.Copied;
    }

    /// <summary>Extracts. Returns the reason for rejecting, if any (null means everything was placed).</summary>
    private async Task<string?> ExtractToAsync(
        byte[] archive,
        IReadOnlyDictionary<string, string> entryPaths,
        string tempDirectory,
        CancellationToken cancellationToken)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(new MemoryStream(archive, writable: false), ZipArchiveMode.Read);
        }
        catch (InvalidDataException ex)
        {
            return $"The source snapshot is not a readable zip: {ex.Message}";
        }

        using (zip)
        {
            if (zip.Entries.Count > _maxFileCount)
            {
                return $"The source snapshot has more entries than the limit ({_maxFileCount}).";
            }

            var extracted = new HashSet<string>(StringComparer.Ordinal);
            var totalBytes = 0L;
            var buffer = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entryPaths.TryGetValue(entry.FullName, out var relativePath) || !extracted.Add(entry.FullName))
                {
                    return $"The source snapshot has an entry that is not a file of the Instrumentation Map, or has it twice: {entry.FullName}";
                }

                if (!ContainedPath.TryCombine(tempDirectory, relativePath, out var targetFile))
                {
                    return $"The source snapshot entry points outside the snapshot directory: {entry.FullName}";
                }

                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                try
                {
                    await using var source = entry.Open();
                    await using var target = File.Create(targetFile);
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        // Do not trust the declared size; count by the amount actually extracted (zip bombs).
                        totalBytes += read;
                        if (totalBytes > _maxTotalBytes)
                        {
                            return $"The source snapshot expands beyond the limit ({_maxTotalBytes} bytes).";
                        }

                        await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (InvalidDataException ex)
                {
                    return $"The source snapshot entry is broken: {entry.FullName}: {ex.Message}";
                }
            }
        }

        return null;
    }

    private static string PrepareTemp(string targetDirectory)
    {
        var tempDirectory = targetDirectory + ".tmp";
        if (Directory.Exists(tempDirectory))
        {
            Directory.Delete(tempDirectory, recursive: true);
        }

        Directory.CreateDirectory(tempDirectory);
        return tempDirectory;
    }

    private static void ReplaceWithTemp(string tempDirectory, string targetDirectory)
    {
        if (Directory.Exists(targetDirectory))
        {
            Directory.Delete(targetDirectory, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(targetDirectory))!);
        Directory.Move(tempDirectory, targetDirectory);
    }

    public async Task<SnapshotCopyResult> CopyDirectoryAsync(string sourceDirectory, string targetDirectory, CancellationToken cancellationToken)
    {
        if (new DirectoryInfo(sourceDirectory).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return SnapshotCopyResult.Rejected($"Source directory is a reparse point and is not copied: {sourceDirectory}");
        }

        // Copy to an adjacent temp and then rename, so that readers never see a partially written copy.
        var tempDirectory = PrepareTemp(targetDirectory);
        try
        {
            var fileCount = 0;
            var totalBytes = 0L;
            foreach (var sourceFile in new DirectoryInfo(sourceDirectory).EnumerateFiles("*", SnapshotEnumeration))
            {
                cancellationToken.ThrowIfCancellationRequested();
                fileCount++;
                totalBytes += sourceFile.Length;
                if (fileCount > _maxFileCount || totalBytes > _maxTotalBytes)
                {
                    // Do not leave partially written files (the next import deletes temp and starts over).
                    Directory.Delete(tempDirectory, recursive: true);
                    return SnapshotCopyResult.Rejected(
                        $"Source directory exceeds the copy limit ({_maxFileCount} files / {_maxTotalBytes} bytes): {sourceDirectory}");
                }

                // The enumeration returns only what is under the copy source (it does not descend into links), so the relative path stays under it.
                var relativePath = Path.GetRelativePath(sourceDirectory, sourceFile.FullName);
                var targetFile = Path.Combine(tempDirectory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                sourceFile.CopyTo(targetFile, overwrite: true);
            }
        }
        catch
        {
            // On failure, do not leave partially written files (the next import deletes temp and starts over).
            Directory.Delete(tempDirectory, recursive: true);
            throw;
        }

        ReplaceWithTemp(tempDirectory, targetDirectory);
        await Task.CompletedTask.ConfigureAwait(false);
        return SnapshotCopyResult.Copied;
    }

    public Task WriteFileAtomicAsync(string filePath, string content, CancellationToken cancellationToken)
        => AtomicTextFile.ReplaceAsync(filePath, content, cancellationToken);

    public ReadResult<byte[]> ReadFileBytes(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return ReadResult<byte[]>.Missing;
        }

        try
        {
            return ReadResult<byte[]>.Read(File.ReadAllBytes(filePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReadResult<byte[]>.Unreadable(ex.Message);
        }
    }
}
