using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Observation.Infrastructure.ObservationConfiguration;

/// <summary>Filesystem adapter for the Observation Set files.</summary>
internal sealed class PhysicalObservationConfigurationFileStore : IObservationConfigurationFileStore
{
    public Task<IReadOnlyList<string>> ListFilesAsync(string directoryPath, string extension, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> files = Directory.Exists(directoryPath)
            ? [.. Directory.EnumerateFiles(directoryPath, "*" + extension, SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal)]
            : [];
        return Task.FromResult(files);
    }

    public Task DeleteAsync(string filePath, CancellationToken cancellationToken)
    {
        File.Delete(filePath);
        return Task.CompletedTask;
    }

    public async Task<ReadResult<string>> ReadAsync(string filePath, CancellationToken cancellationToken)
    {
        // Absence is expected (the first launch), so return it as a result. Unreadable (an IO failure) throws, and the caller records it as a persistence failure.
        try
        {
            return ReadResult<string>.Read(await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ReadResult<string>.Missing;
        }
    }

    public Task WriteAtomicAsync(string filePath, string content, CancellationToken cancellationToken)
        => AtomicTextFile.ReplaceAsync(filePath, content, cancellationToken);
}
