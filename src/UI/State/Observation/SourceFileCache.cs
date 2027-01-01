using System.Collections.Concurrent;
using RealtimeDebugger.UI.Public;

namespace RealtimeDebugger.UI.State.Observation;

/// <summary>
/// Holds the lines of displayed source per path read. A storage location to avoid rereading the same contents on every tick.
/// </summary>
/// <remarks>
/// The key is the absolute path. A Build Snapshot has a different path per build, and the current disk has one path, so
/// "where it was read from" is the key as is (<c>SourceLocationProjection</c> decides the authority of the displayed source).
/// </remarks>
internal sealed class SourceFileCache(ISourceFileReader reader)
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _lines = new(StringComparer.Ordinal);

    /// <summary>Returns the result of reading. If it cannot be read, returns the reason (absent, unreadable), so that the display side can tell it apart from "not selected" and "an empty file".</summary>
    /// <remarks>
    /// **Only lines that were read are remembered**. If failures were remembered, a transient state such as a lock right after a build or an unresolved root path
    /// would leave the file permanently unreadable (the cache has no entry for invalidation, so it would not be fixed until the debugger is restarted).
    /// A failure is retried at the next render.
    /// </remarks>
    public SourceFileRead Read(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath))
        {
            return SourceFileRead.NotFound;
        }

        if (_lines.TryGetValue(absolutePath, out var cached))
        {
            return SourceFileRead.Of(cached);
        }

        var read = reader.Read(absolutePath);
        if (read.Status == SourceFileReadStatus.Read)
        {
            _lines.TryAdd(absolutePath, read.Lines);
        }

        return read;
    }
}
