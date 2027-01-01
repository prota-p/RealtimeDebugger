using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Screenshots;

/// <summary>Window Selector. Points to a window by a partial match of the title (case-insensitive) and, optionally, a match of the process name (without extension).</summary>
/// <remarks>Window handles are not persisted because they change on every launch. Having no matching window is Unbound (a normal case), and the selector itself remains valid.</remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed record WindowSelector
{
    public WindowSelector(string titleContains, string? processName = null)
    {
        if (!IsValidTitleContains(titleContains))
        {
            throw new ArgumentException("TitleContains must be non-empty and not whitespace only.", nameof(titleContains));
        }

        TitleContains = titleContains;
        ProcessName = string.IsNullOrWhiteSpace(processName) ? null : processName;
    }

    public string TitleContains { get; }

    public string? ProcessName { get; }

    /// <summary>Lexical contract of the title fragment. Empty or whitespace only does not specify anything.</summary>
    public static bool IsValidTitleContains(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <summary>Whether the window's title and process name match this selector.</summary>
    public bool Matches(string title, string processName)
        => title.Contains(TitleContains, StringComparison.OrdinalIgnoreCase)
           && (ProcessName is null || string.Equals(processName, ProcessName, StringComparison.OrdinalIgnoreCase));
}
