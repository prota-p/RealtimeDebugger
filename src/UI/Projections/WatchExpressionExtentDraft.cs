using System.Globalization;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Inspect;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The three numbers of the extent of a Watch Expression (null is the default). The Step Limit is not handled on the screen, so it is not held.</summary>
public sealed record WatchExpressionExtent(int? Depth, int? Elements, int? Chars)
{
    /// <summary>Only the summary (all three are the default).</summary>
    public static readonly WatchExpressionExtent SummaryOnly = new(null, null, null);
}

/// <summary>The text of the fields in the extent popover (`Extent…`). An empty field is the default, and the ranges are the same as the configuration validation.</summary>
/// <param name="Elements">The text of the `Elements` field.</param>
/// <param name="Depth">The text of the `Depth` field.</param>
/// <param name="Chars">The text of the `Chars` field.</param>
public sealed record WatchExpressionExtentDraft(string Elements, string Depth, string Chars)
{
    /// <summary>Empty fields (only the summary).</summary>
    public static readonly WatchExpressionExtentDraft Empty = new(string.Empty, string.Empty, string.Empty);

    /// <summary>Turns the current extent into the text of the fields. Numbers equal to the default become empty (the field shows the default number faintly).</summary>
    public static WatchExpressionExtentDraft Of(WatchExpression? watchExpression) => watchExpression?.Normalized() is { } normalized
        ? new(Text(normalized.Elements), Text(normalized.Depth), Text(normalized.Chars))
        : Empty;

    /// <summary>Whether the `Elements` field can be read (empty, or 0 to 1,000).</summary>
    public bool IsElementsValid => TryRead(Elements, 0, TraceValueExtent.MaxElements, out _);

    /// <summary>Whether the `Depth` field can be read (empty, or 0 to 3).</summary>
    public bool IsDepthValid => TryRead(Depth, 0, TraceValueExtent.MaxDepth, out _);

    /// <summary>Whether the `Chars` field can be read (empty, or 1 to 65,536).</summary>
    public bool IsCharsValid => TryRead(Chars, 1, TraceValueExtent.MaxChars, out _);

    /// <summary>Turns the three fields into an extent. False if even one field cannot be read (not put into effect).</summary>
    public bool TryRead(out WatchExpressionExtent extent)
    {
        if (TryRead(Elements, 0, TraceValueExtent.MaxElements, out var elements)
            && TryRead(Depth, 0, TraceValueExtent.MaxDepth, out var depth)
            && TryRead(Chars, 1, TraceValueExtent.MaxChars, out var chars))
        {
            extent = new WatchExpressionExtent(depth, elements, chars);
            return true;
        }

        extent = WatchExpressionExtent.SummaryOnly;
        return false;
    }

    // Empty is the default (null). Numbers may have `,` as a digit separator.
    private static bool TryRead(string draft, int min, int max, out int? value)
    {
        var trimmed = draft.Trim();
        if (trimmed.Length == 0)
        {
            value = null;
            return true;
        }

        if (int.TryParse(trimmed, NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max)
        {
            value = number;
            return true;
        }

        value = null;
        return false;
    }

    private static string Text(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
}
