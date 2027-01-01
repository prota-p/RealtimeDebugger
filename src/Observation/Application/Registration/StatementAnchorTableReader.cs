using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Protocol.InstrumentationMap;
using System.IO.Compression;
using System.Text;

namespace RealtimeDebugger.Observation.Application.Registration;

/// <summary>Builds, in memory, the table of anchors per statement (<see cref="StatementAnchorTable"/>) from the source zip that arrived at registration.</summary>
/// <remarks>
/// Never reads the snapshot on disk (so that it can be built even without `.rtd/`). The zip is untrusted input, so only the entries for files in the Map are read, and
/// the decompressed amount is limited. If it cannot be read, returns a table without source (does not stop the registration).
/// </remarks>
internal static class StatementAnchorTableReader
{
    /// <summary>A legitimate snapshot is tens of MB.</summary>
    public const long DefaultMaxTotalBytes = 256L * 1024 * 1024;

    public static StatementAnchorTable Read(ProjectInstrumentationMap map, byte[]? archive, long maxTotalBytes = DefaultMaxTotalBytes)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (archive == null)
        {
            return StatementAnchorTable.WithoutSource(map);
        }

        try
        {
            var lines = ReadLines(map, archive, maxTotalBytes);
            return lines == null
                ? StatementAnchorTable.WithoutSource(map)
                : StatementAnchorTable.Build(map, fileId => lines.GetValueOrDefault(fileId));
        }
        catch (InvalidDataException)
        {
            // The reason for a broken zip is written to the state by the code that takes in the snapshot (BuildSnapshotStore).
            return StatementAnchorTable.WithoutSource(map);
        }
    }

    /// <summary>fileId → lines. null if the limit is exceeded (never builds a partial table).</summary>
    private static Dictionary<int, string[]>? ReadLines(ProjectInstrumentationMap map, byte[] archive, long maxTotalBytes)
    {
        var fileIdOfEntry = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var fileId = 0; fileId < map.FileMappings.Count; fileId++)
        {
            fileIdOfEntry.TryAdd(SourceSnapshotArchive.EntryName(map.FileMappings[fileId].FileRelativePath), fileId);
        }

        var lines = new Dictionary<int, string[]>();
        var totalBytes = 0L;
        var buffer = new byte[81920];
        using var zip = new ZipArchive(new MemoryStream(archive, writable: false), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            if (!fileIdOfEntry.TryGetValue(entry.FullName, out var fileId) || lines.ContainsKey(fileId))
            {
                continue;
            }

            using var content = new MemoryStream();
            using (var source = entry.Open())
            {
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    // Do not trust the declared size; count the amount actually decompressed.
                    totalBytes += read;
                    if (totalBytes > maxTotalBytes)
                    {
                        return null;
                    }

                    content.Write(buffer, 0, read);
                }
            }

            lines[fileId] = SplitLines(Decode(content));
        }

        return lines;
    }

    /// <summary>Reads in the same way as the default of the C# compiler.</summary>
    private static string Decode(MemoryStream content)
    {
        content.Position = 0;
        using var reader = new StreamReader(content, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>Splits by the way the PDB counts lines (CR LF, LF, CR).</summary>
    private static string[] SplitLines(string text)
        => text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
}
