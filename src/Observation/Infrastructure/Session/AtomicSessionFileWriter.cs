using RealtimeDebugger.Observation.Application.Session;

namespace RealtimeDebugger.Observation.Infrastructure.Session;

/// <summary>Physical IO adapter for session output. Atomic replacement by temp + rename, so that readers (AI) never see a partially written file.</summary>
internal sealed class AtomicSessionFileWriter : ISessionFileWriter
{
    public Task InitializeSessionDirectoryAsync(string sessionDirectory, CancellationToken cancellationToken)
    {
        // Recursive deletion is destructive on a wrong path, so the physical layer also verifies that the path has the form `.rtd/session` (the caller's construction is the authority).
        var trimmed = Path.TrimEndingDirectorySeparator(sessionDirectory);
        var directoryName = Path.GetFileName(trimmed);
        var parentName = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
        if (directoryName != SessionFileLayout.SessionDirectoryName || parentName != SessionFileLayout.RtdDirectoryName)
        {
            throw new ArgumentException(
                $"Refusing to initialize a directory that is not '{SessionFileLayout.RtdDirectoryName}/{SessionFileLayout.SessionDirectoryName}': {sessionDirectory}",
                nameof(sessionDirectory));
        }

        if (Directory.Exists(sessionDirectory))
        {
            Directory.Delete(sessionDirectory, recursive: true);
        }

        RtdGitIgnore.EnsureFor(sessionDirectory);
        return Task.CompletedTask;
    }

    public Task WriteFileAtomicAsync(string filePath, string content, CancellationToken cancellationToken)
        => AtomicTextFile.ReplaceAsync(filePath, content, cancellationToken);

    public async Task AppendFileAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Assumes that appends receive only content that is complete per line (the writer serializes with a single consumer).
        await File.AppendAllTextAsync(filePath, content, cancellationToken).ConfigureAwait(false);
    }

    public Task DeleteFileAsync(string filePath, CancellationToken cancellationToken)
    {
        File.Delete(filePath);
        return Task.CompletedTask;
    }
}
