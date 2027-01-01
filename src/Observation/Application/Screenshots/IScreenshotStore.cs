using RealtimeDebugger.Observation.Application.Files;

namespace RealtimeDebugger.Observation.Application.Screenshots;

/// <summary>Physical IO port for `Screenshot`s.</summary>
/// <remarks>
/// The capture worker is a synchronous loop on one dedicated thread, so this port is synchronous too (no sync-over-async).
/// Only the worker thread calls it, so implementations have no exclusion.
/// The index is replaced atomically (temp + rename), so that readers (UI / AI / Freeze) never see a half-written index during compaction.
/// </remarks>
internal interface IScreenshotStore
{
    /// <summary>Limit on one image to read (32 MB). Captured images (JPEG with a limit on the long edge) are orders of magnitude smaller. An image over the limit is "unreadable" (distinct from "missing").</summary>
    const long MaxImageBytes = 32L * 1024 * 1024;

    /// <summary>Limit on the index (`screenshots.jsonl`) to read (64 MB). A row is about 200 bytes, and a legitimate index is orders of magnitude smaller. An index over the limit is "unreadable" (distinct from a run that was not captured).</summary>
    const long MaxIndexBytes = 64L * 1024 * 1024;

    /// <summary>Appends one row to the end of the index (creates the parent directory if it does not exist).</summary>
    void AppendIndexLine(string indexFilePath, string line);

    /// <summary>Replaces the whole index (cleanup of rows that died by eviction = compaction).</summary>
    void ReplaceIndexAtomic(string indexFilePath, IReadOnlyList<string> lines);

    /// <summary>Writes an image (creates the parent directory if it does not exist). A second image for the same tick overwrites the first.</summary>
    void WriteImage(string filePath, ReadOnlyMemory<byte> content);

    /// <summary>Deletes an image (does nothing if it does not exist).</summary>
    void DeleteImage(string filePath);

    /// <summary>Reads an image. Returns missing (already evicted), too large (over <see cref="MaxImageBytes"/>), and unreadable (IO failure) as distinct results.</summary>
    ReadResult<ReadOnlyMemory<byte>> ReadImage(string filePath);

    /// <summary>Reads the rows of the index. Returns missing (a run that was not captured), too large (over <see cref="MaxIndexBytes"/>), and unreadable as distinct results (used by the reading side of Recordings).</summary>
    ReadResult<IReadOnlyList<string>> ReadIndexLines(string indexFilePath);
}
