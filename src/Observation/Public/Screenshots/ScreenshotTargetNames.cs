using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;

namespace RealtimeDebugger.Observation.Public.Screenshots;

/// <summary>Spelling of <see cref="ScreenshotTargetKind"/>. The same words are used in the `target` field of the configuration file (`config/observation/screenshots.json`), the Control API and `screenshots.jsonl`, and in `data-*` of the UI.</summary>
/// <remarks>The rules of the external vocabulary (<see cref="ExternalVocabulary"/>) make the spelling. This is the entry point that exposes it to the UI and to configuration input.</remarks>
public static class ScreenshotTargetNames
{
    /// <summary>List of accepted spellings (attached to the reason for a rejection).</summary>
    public static string All { get; } = string.Join(", ", Enum.GetValues<ScreenshotTargetKind>().Select(kind => $"'{Of(kind)}'"));

    public static string Of(ScreenshotTargetKind kind) => ExternalVocabulary.NameOf(kind);

    public static bool TryParse(string? value, out ScreenshotTargetKind kind) => ExternalVocabulary.TryParse(value, out kind);
}
