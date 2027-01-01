using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Physical IO port for Build Snapshots (source copy + Map). Handles taking in, copying, and reading for verification.</summary>
internal interface IBuildSnapshotFileStore
{
    bool FileExists(string filePath);

    /// <summary>Extracts the source zip that arrived at registration (extracts to temp and then renames; readers never see it half-written).</summary>
    /// <remarks>
    /// Only the entries in <paramref name="entryPaths"/> (zip entry name → relative path under the folder) are accepted. For any other entry, a duplicate of the same entry,
    /// a path that goes outside the folder, a count or total extracted size over the limit, or a broken zip, returns a rejected result without placing anything (never takes in only a part).
    /// </remarks>
    Task<SnapshotCopyResult> ExtractArchiveAsync(byte[] archive, IReadOnlyDictionary<string, string> entryPaths, string targetDirectory, CancellationToken cancellationToken);

    /// <summary>Copies a directory recursively (close to atomic: copies to temp and then renames; readers never see a half-written copy).</summary>
    /// <remarks>
    /// Never follows reparse points (junctions, symlinks) (never copies anything outside the folder). If the count or total size exceeds the limit,
    /// or the copy source itself is a reparse point, returns a rejected result without copying (never leaves anything half-written).
    /// </remarks>
    Task<SnapshotCopyResult> CopyDirectoryAsync(string sourceDirectory, string targetDirectory, CancellationToken cancellationToken);

    /// <summary>Creates the parent directory, and writes the whole file by atomic replacement.</summary>
    Task WriteFileAtomicAsync(string filePath, string content, CancellationToken cancellationToken);

    /// <summary>Reads the raw bytes of a file. Returns missing and unreadable as distinct results.</summary>
    ReadResult<byte[]> ReadFileBytes(string filePath);
}

/// <summary>Result of copying or extracting a snapshot. Has a reason when rejected (over a limit, the copy source is a link, or the zip does not match the Map).</summary>
internal readonly record struct SnapshotCopyResult(bool IsCopied, string RejectionReason)
{
    public static SnapshotCopyResult Copied { get; } = new(true, string.Empty);

    public static SnapshotCopyResult Rejected(string reason) => new(false, reason);
}
