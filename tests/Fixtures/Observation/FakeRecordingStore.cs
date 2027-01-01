using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Recording;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>An in-memory fake of IRecordingStore. Holds the written files by their full paths, and the read side (listing, loading) returns from the same dictionary.</summary>
internal sealed class FakeRecordingStore : IRecordingStore
{
    public Dictionary<string, string> Written { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<string> CreateRecordingDirectoryAsync(string recordingsRoot, string baseName, CancellationToken cancellationToken)
        => Task.FromResult(Path.Combine(recordingsRoot, baseName));

    /// <summary>Called just before a write (for tests that look from outside at the state partway through writing).</summary>
    public Action<string>? BeforeWrite { get; set; }

    public Task WriteFileAsync(string filePath, string content, CancellationToken cancellationToken)
    {
        BeforeWrite?.Invoke(filePath);
        Written[filePath] = content;
        return Task.CompletedTask;
    }

    public IReadOnlyList<string> EnumerateRecordingDirectoryNames(string recordingsRoot)
    {
        var prefix = recordingsRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return [.. Written.Keys
            .Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(path => path[prefix.Length..].Split(Path.DirectorySeparatorChar)[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)];
    }

    public bool DeleteRecordingDirectory(string recordingsRoot, string directoryName)
    {
        var prefix = Path.Combine(recordingsRoot, directoryName) + Path.DirectorySeparatorChar;
        var files = Written.Keys.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        files.ForEach(path => Written.Remove(path));
        return files.Count > 0;
    }

    /// <summary>The files read and the size limit passed for each (to check that the reader passes the limit for each kind).</summary>
    public Dictionary<string, long> ReadLimits { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Files treated as larger than the limit (to cause "too large" without creating a string of the real size).</summary>
    public HashSet<string> TooLargeFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<ReadResult<string>> ReadFileAsync(string filePath, long maxBytes, CancellationToken cancellationToken)
    {
        ReadLimits[filePath] = maxBytes;
        if (TooLargeFiles.Contains(filePath))
        {
            return Task.FromResult(ReadResult<string>.TooLarge("larger than the limit"));
        }
        if (!Written.TryGetValue(filePath, out var content))
        {
            return Task.FromResult(ReadResult<string>.Missing);
        }

        return Task.FromResult(content.Length <= maxBytes ? ReadResult<string>.Read(content) : ReadResult<string>.TooLarge("larger than the limit"));
    }
}
