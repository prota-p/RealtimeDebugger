using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>The zip form of the build snapshot (<see cref="InstrumentationMapFile.EmbeddedSourceSnapshotResourceName"/>) embedded in the DLL.</summary>
/// <remarks>
/// An entry name is the Map's <c>FileRelativePath</c> with <c>/</c> as the separator (a zip rule); the content is the bytes of the build-time source as is.
/// The writer is Transformation and the reader is the debugger. The debuggee does not read the contents and handles them as raw bytes.
/// </remarks>
public static class SourceSnapshotArchive
{
    // Entries carry no real time (the time of the source back then has no meaning, and the same source must produce the same zip). The oldest time that zip can represent.
    private static readonly DateTimeOffset EntryTimestamp = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static string EntryName(string fileRelativePath) => fileRelativePath.Replace('\\', '/');

    public static byte[] Create(IReadOnlyList<(string FileRelativePath, byte[] Content)> files)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (fileRelativePath, content) in files)
            {
                var entry = archive.CreateEntry(EntryName(fileRelativePath), CompressionLevel.Optimal);
                entry.LastWriteTime = EntryTimestamp;
                using var stream = entry.Open();
                stream.Write(content, 0, content.Length);
            }
        }

        return output.ToArray();
    }
}
