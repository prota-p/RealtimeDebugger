using System.Text.Json;

namespace RealtimeDebugger.Observation.Application.Files;

/// <summary>Checks that the required fields are all present when reading back files that AI reads.</summary>
/// <remarks>
/// The writer omits null fields and fields whose omission has a meaning defined by the specification (such as an evaluation status of Ok). When the reader maps to a type, missing required fields are also
/// filled with 0, the year 1970, or empty, and would claim to be facts. A row whose required field is missing or null is treated as a "broken row", and the caller counts it.
/// </remarks>
internal static class RequiredJsonProperties
{
    /// <summary>Whether it is an object that has all the named fields, none of which is null.</summary>
    public static bool HasAll(JsonElement element, params ReadOnlySpan<string> names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                return false;
            }
        }

        return true;
    }
}
