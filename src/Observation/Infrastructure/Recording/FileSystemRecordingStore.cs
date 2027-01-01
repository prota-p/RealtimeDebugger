using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Recording;

namespace RealtimeDebugger.Observation.Infrastructure.Recording;

/// <summary>Physical IO adapter for Recordings. Writing is done once at Freeze, and there is no initialization or deletion at startup as with `.rtd/session/` (Recordings are permanent).</summary>
internal sealed class FileSystemRecordingStore : IRecordingStore
{
    public Task<string> CreateRecordingDirectoryAsync(string recordingsRoot, string baseName, CancellationToken cancellationToken)
    {
        RtdGitIgnore.EnsureFor(recordingsRoot);
        var candidate = Path.Combine(recordingsRoot, baseName);
        for (var suffix = 2; Directory.Exists(candidate); suffix++)
        {
            candidate = Path.Combine(recordingsRoot, $"{baseName}_{suffix}");
        }

        Directory.CreateDirectory(candidate);
        return Task.FromResult(candidate);
    }

    public async Task WriteFileAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(filePath, content, cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<string> EnumerateRecordingDirectoryNames(string recordingsRoot)
        => Directory.Exists(recordingsRoot)
            ? [.. Directory.EnumerateDirectories(recordingsRoot).Select(Path.GetFileName).OfType<string>()]
            : [];

    public bool DeleteRecordingDirectory(string recordingsRoot, string directoryName)
    {
        // A second line of defense behind the caller's check: only a child of the root, by its own name.
        var directory = new DirectoryInfo(Path.Combine(recordingsRoot, directoryName));
        if (!directory.Exists
            || !string.Equals(directory.Name, directoryName, StringComparison.Ordinal)
            || !string.Equals(directory.Parent?.FullName, new DirectoryInfo(recordingsRoot).FullName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        DeleteWithoutFollowingLinks(directory);
        return true;
    }

    // A link (junction, symbolic link) is removed as a link: what it points to is outside the Recording and is never deleted.
    private static void DeleteWithoutFollowingLinks(DirectoryInfo directory)
    {
        if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var child in directory.EnumerateDirectories())
            {
                DeleteWithoutFollowingLinks(child);
            }

            foreach (var file in directory.EnumerateFiles())
            {
                file.Delete();
            }
        }

        directory.Delete(recursive: false);
    }

    public async Task<ReadResult<string>> ReadFileAsync(string filePath, long maxBytes, CancellationToken cancellationToken)
    {
        var file = new FileInfo(filePath);
        if (!file.Exists)
        {
            return ReadResult<string>.Missing;
        }

        return file.Length <= maxBytes
            ? ReadResult<string>.Read(await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false))
            : ReadResult<string>.TooLarge($"{file.Length} bytes is larger than the limit of {maxBytes} bytes.");
    }
}
