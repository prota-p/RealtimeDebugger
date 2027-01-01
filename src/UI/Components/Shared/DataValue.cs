using System.Text.Json;
using RealtimeDebugger.UI.Projections;

namespace RealtimeDebugger.UI.Components.Shared;

/// <summary>Turns an enum into a `data-*` value. Uses the same naming rule (camelCase enum names) as the JSON of the Control API through the same implementation, so that the vocabulary does not split between the UI's DOM and the output AI reads (coding-standards-ui.md「マークアップ」).</summary>
internal static class DataValue
{
    public static string Of<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    /// <summary>Mark of the origin of a value (`data-origin`). Aligned to `watch-expression`, which CSS and readers already read, so the separator is a hyphen.</summary>
    public static string Of(ValueOrigin origin) => origin switch
    {
        ValueOrigin.WatchExpression => "watch-expression",
        ValueOrigin.Inspect => "inspect",
        _ => "local",
    };
}
