using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using System.IO.Compression;

namespace RealtimeDebugger.Observation.Application.Registration;

/// <summary>Validates an Instrumentation Map that Observation received from outside, exactly once before use (both those that arrive at registration and the bundled Map of a Recording).</summary>
/// <remarks>
/// <para>
/// A Map is something the debuggee sent or the content of a Recording handed over by people: untrusted input.
/// null elements and out-of-range indexes are rejected by the shared validation (<see cref="InstrumentationMapContract"/>), and paths that point outside the folder are rejected here.
/// Once a Map has passed, those that read it later (Control API, UI projections, the session writer) may use its indexes and paths as is.
/// <c>ProjectAbsolutePath</c> is not checked (it may be a path of another PC or OS; <see cref="ReadableProjectRoot"/> decides whether it may be read).
/// </para>
/// <para>
/// If invalid, <see cref="InvalidDataException"/>. At registration it becomes a rejection and a Notice; for a Recording, "no bundled Map".
/// </para>
/// </remarks>
internal static class InstrumentationMapValidation
{
    /// <summary>Limit on the size of the Map JSON (64 MB; at registration, the size after decompression). A legitimate Map is a few MB.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    public static void Validate(ProjectInstrumentationMap map)
    {
        // The validation shared by the reader and the writer checks the shape (null, indexes, hashes). This adds the guard only for Observation, which uses the paths.
        InstrumentationMapContract.Validate(map);

        foreach (var file in map.FileMappings)
        {
            // Only relative paths under the folder (the project folder, the snapshot). Reject absolute paths, `..`, drives, and UNC.
            if (!RelativePathContract.IsValid(file.FileRelativePath))
            {
                throw new InvalidDataException("Instrumentation Map contains an invalid FileRelativePath.");
            }
        }
    }

    /// <summary>Decompresses the Map that arrived at registration (gzipped JSON) up to the limit, reads it, and validates it.</summary>
    public static ProjectInstrumentationMap ReadRegistered(byte[] compressedMap)
    {
        if (compressedMap.Length == 0)
        {
            throw new InvalidDataException("Project registration carries no Instrumentation Map (it did not fit in one message).");
        }

        using var json = new MemoryStream();
        using (var gzip = new GZipStream(new MemoryStream(compressedMap, writable: false), CompressionMode.Decompress))
        {
            // There is no declared size, so count the decompressed amount (zip bombs).
            var buffer = new byte[81920];
            int read;
            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (json.Length + read > MaxFileBytes)
                {
                    throw new InvalidDataException($"Instrumentation Map expands beyond {MaxFileBytes} bytes.");
                }

                json.Write(buffer, 0, read);
            }
        }

        json.Position = 0;
        var map = ProjectInstrumentationMapSerializer.Deserialize(json)
            ?? throw new InvalidDataException("Instrumentation Map is empty.");
        Validate(map);
        return map;
    }

    /// <summary>The project folder of the Map, if this debugger may read it as the current disk (a local absolute path on this PC). Anything else (paths of another OS, UNC, or devices) is null and is never read.</summary>
    /// <remarks>For UNC, Windows goes to authenticate with the other side the moment it is opened, so the guard is not reading it, rather than rejecting it (the registration goes through).</remarks>
    public static string? ReadableProjectRoot(ProjectInstrumentationMap map)
        => ContainedPath.IsLocalAbsolutePath(map.ProjectAbsolutePath) ? map.ProjectAbsolutePath : null;
}
