using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RealtimeDebugger.Observation.Application.Files;

/// <summary>JSON settings shared by the files that AI reads (trace-log, execution-activity, session / run manifests, Recording, the screenshot index).</summary>
/// <remarks>
/// Does not escape non-ASCII to \uXXXX (AI must be able to match it with a raw grep; the output is a local file and is not placed in an HTML context).
/// null fields are omitted, and names are camelCase. Vocabulary is held as enums and turned into strings by <see cref="ExternalVocabularyEnumConverter"/>.
/// </remarks>
internal static class AiReadableFileJson
{
    /// <summary>Settings without indentation, for one record per line (JSONL) and single-line JSON.</summary>
    public static JsonSerializerOptions Options { get; } = Create(writeIndented: false);

    /// <summary>Settings with indentation, for JSON with one document per file.</summary>
    public static JsonSerializerOptions IndentedOptions { get; } = Create(writeIndented: true);

    private static JsonSerializerOptions Create(bool writeIndented)
    {
        var options = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = writeIndented,
        };
        options.Converters.Add(new ExternalVocabularyEnumConverter());
        return options;
    }
}
