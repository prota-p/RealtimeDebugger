namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>Lexical contract common to the persisted representations of <c>ProjectStableKey</c>.</summary>
/// <remarks>
/// A contract so that the writer of the Instrumentation Map and configuration input that refers to values in the Map use the same rules.
/// Does not search for existing paths or correct casing; validates the received string as is.
/// </remarks>
public static class ProjectStableKeyContract
{
    /// <summary>Returns whether the value can be stored in the Instrumentation Map. An empty string means that the `.rtd/` marker is absent.</summary>
    public static bool IsValidMapValue(string? value)
        => value != null && (value.Length == 0 || IsValidAddressableValue(value));

    /// <summary>Returns whether the value is valid for configuration to name a Project.</summary>
    public static bool IsValidObservationConfigurationValue(string? value)
        => IsValidAddressableValue(value);

    private static bool IsValidAddressableValue(string? value)
    {
        // Only ".", which denotes the root project, is an exception to the ban on dot segments.
        if (value == ".")
        {
            return true;
        }

        // The only separator is `/`. The segment rules (drives, `..`, reserved names, etc.) are the same as in the relative path contract.
        return !string.IsNullOrWhiteSpace(value) && RelativePathContract.IsValid(value, allowBackslash: false);
    }
}
