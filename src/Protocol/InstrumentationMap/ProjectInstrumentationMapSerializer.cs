using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>Stateless conversion operations that fix the file serialization rules (JSON options) of ProjectInstrumentationMap in one place.</summary>
/// <remarks>
/// The writer (the build-time output of Transformation) and the two kinds of readers (file loading in Observation / the embedded resource in Instrumentation)
/// share this contract. If the options diverge between callers, reading and writing break silently, so
/// the JSON options for ProjectInstrumentationMap are held only by <see cref="ProjectInstrumentationMapJsonContext"/>, and only this type uses it.
/// Every read and write checks the shape of the contents with <see cref="InstrumentationMapContract.Validate"/> (<see cref="InvalidDataException"/> if it fails).
/// </remarks>
public static class ProjectInstrumentationMapSerializer
{
    private static ProjectInstrumentationMapJsonContext Json => ProjectInstrumentationMapJsonContext.Default;

    public static string Serialize(ProjectInstrumentationMap map)
    {
        InstrumentationMapContract.Validate(map);
        return JsonSerializer.Serialize(map, Json.ProjectInstrumentationMap);
    }

    public static ProjectInstrumentationMap? Deserialize(string json)
        => ValidateIfPresent(JsonSerializer.Deserialize(json, Json.ProjectInstrumentationMap));

    public static ProjectInstrumentationMap? Deserialize(Stream stream)
        => ValidateIfPresent(JsonSerializer.Deserialize(stream, Json.ProjectInstrumentationMap));

    /// <summary>Serializes to the form embedded in the DLL (gzipped UTF-8 JSON).</summary>
    public static byte[] SerializeCompressed(ProjectInstrumentationMap map)
    {
        var json = Encoding.UTF8.GetBytes(Serialize(map));
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(json, 0, json.Length);
        }

        return output.ToArray();
    }

    public static ProjectInstrumentationMap? DeserializeCompressed(Stream compressed)
    {
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        return Deserialize(gzip);
    }

    public static string DecompressToJson(byte[] compressed)
    {
        using var input = new MemoryStream(compressed);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static ProjectInstrumentationMap? ValidateIfPresent(ProjectInstrumentationMap? map)
    {
        if (map != null)
        {
            InstrumentationMapContract.Validate(map);
        }

        return map;
    }
}
