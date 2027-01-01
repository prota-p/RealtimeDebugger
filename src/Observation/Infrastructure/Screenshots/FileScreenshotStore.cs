using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.Screenshots;

namespace RealtimeDebugger.Observation.Infrastructure.Screenshots;

/// <summary>Physical IO adapter for `Screenshot`. The index is replaced by temp + rename so that readers never see a partially written file (the same practice as the other session output).</summary>
internal sealed class FileScreenshotStore : IScreenshotStore
{
    public void AppendIndexLine(string indexFilePath, string line)
    {
        EnsureDirectory(indexFilePath);
        File.AppendAllText(indexFilePath, line);
    }

    public void ReplaceIndexAtomic(string indexFilePath, IReadOnlyList<string> lines)
        => AtomicTextFile.Replace(indexFilePath, string.Concat(lines));

    public void WriteImage(string filePath, ReadOnlyMemory<byte> content)
    {
        EnsureDirectory(filePath);

        // Images are not appended to, so they do not go through temp. They are written before the index row, so a reader encounters "the row exists but the image does not"
        // only on eviction (the reader contract of configuration-persistence.md「観測事実の run 次元」).
        using var stream = File.Create(filePath);
        stream.Write(content.Span);
    }

    public void DeleteImage(string filePath) => File.Delete(filePath);

    public ReadResult<ReadOnlyMemory<byte>> ReadImage(string filePath)
    {
        // Images in a Recording are passed between people, so their size is not trusted. An image over the limit is "unreadable" (distinguished from "absent").
        // The length is checked on the opened stream (even if the file is replaced between checking and reading, the amount read does not exceed the limit).
        if (!File.Exists(filePath))
        {
            return ReadResult<ReadOnlyMemory<byte>>.Missing;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > IScreenshotStore.MaxImageBytes)
            {
                return ReadResult<ReadOnlyMemory<byte>>.TooLarge($"{stream.Length} bytes is larger than the limit of {IScreenshotStore.MaxImageBytes} bytes.");
            }

            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            return ReadResult<ReadOnlyMemory<byte>>.Read(buffer);
        }
        catch (FileNotFoundException)
        {
            // Evicted between checking and opening.
            return ReadResult<ReadOnlyMemory<byte>>.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReadResult<ReadOnlyMemory<byte>>.Unreadable(ex.Message);
        }
    }

    public ReadResult<IReadOnlyList<string>> ReadIndexLines(string indexFilePath)
    {
        // The index in a Recording is passed between people. Do not read it whole without checking its size (distinguished from a run that was not captured).
        var file = new FileInfo(indexFilePath);
        if (!file.Exists)
        {
            return ReadResult<IReadOnlyList<string>>.Missing;
        }

        if (file.Length > IScreenshotStore.MaxIndexBytes)
        {
            return ReadResult<IReadOnlyList<string>>.TooLarge($"{file.Length} bytes is larger than the limit of {IScreenshotStore.MaxIndexBytes} bytes.");
        }

        try
        {
            return ReadResult<IReadOnlyList<string>>.Read(File.ReadAllLines(indexFilePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReadResult<IReadOnlyList<string>>.Unreadable(ex.Message);
        }
    }

    private static void EnsureDirectory(string filePath)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
