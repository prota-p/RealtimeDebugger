using System.Text.Json;

namespace RealtimeDebugger.Tests.Fixtures;

/// <summary>A helper that parses the body of JSONL (one JSON per line) into a list of elements.</summary>
internal static class JsonLines
{
    /// <summary>Discards empty lines and parses line by line. Returns clones, so that they stay usable after the <see cref="JsonDocument"/> is disposed.</summary>
    public static List<JsonElement> Parse(string content)
        => [.. content.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())];
}
