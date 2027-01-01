using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>The files of Observation Sets in memory. Read and write failures can be injected, and writes and deletes are recorded in order.</summary>
internal sealed class FakeObservationConfigurationFileStore : IObservationConfigurationFileStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly List<FileWrite> _writes = [];
    private readonly List<string> _deletes = [];

    /// <summary>Throws on both listing and reading (the whole folder is unreadable).</summary>
    public Exception? ReadFailure { get; set; }

    public Exception? WriteFailure { get; set; }

    public int ReadCount { get; private set; }

    /// <summary>The writes (only successful ones; oldest first).</summary>
    public IReadOnlyList<FileWrite> Writes
    {
        get
        {
            lock (_gate)
            {
                return [.. _writes];
            }
        }
    }

    /// <summary>The deleted files (oldest first).</summary>
    public IReadOnlyList<string> Deletes
    {
        get
        {
            lock (_gate)
            {
                return [.. _deletes];
            }
        }
    }

    public void Put(string filePath, string content)
    {
        lock (_gate)
        {
            _files[filePath] = content;
        }
    }

    public string? ContentOf(string filePath)
    {
        lock (_gate)
        {
            return _files.TryGetValue(filePath, out var content) ? content : null;
        }
    }

    public Task<IReadOnlyList<string>> ListFilesAsync(string directoryPath, string extension, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ReadCount++;
            if (ReadFailure != null)
            {
                return Task.FromException<IReadOnlyList<string>>(ReadFailure);
            }

            IReadOnlyList<string> files = [.. _files.Keys
                .Where(path => Path.GetDirectoryName(path) == Path.TrimEndingDirectorySeparator(directoryPath)
                    && path.EndsWith(extension, StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)];
            return Task.FromResult(files);
        }
    }

    public Task<ReadResult<string>> ReadAsync(string filePath, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ReadCount++;
            if (ReadFailure != null)
            {
                return Task.FromException<ReadResult<string>>(ReadFailure);
            }

            return Task.FromResult(_files.TryGetValue(filePath, out var content) ? ReadResult<string>.Read(content) : ReadResult<string>.Missing);
        }
    }

    public Task WriteAtomicAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (WriteFailure != null)
            {
                return Task.FromException(WriteFailure);
            }

            _files[filePath] = content;
            _writes.Add(new FileWrite(filePath, content));
            return Task.CompletedTask;
        }
    }

    public Task DeleteAsync(string filePath, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (WriteFailure != null)
            {
                return Task.FromException(WriteFailure);
            }

            _files.Remove(filePath);
            _deletes.Add(filePath);
            return Task.CompletedTask;
        }
    }

    public sealed record FileWrite(string FilePath, string Content);
}
