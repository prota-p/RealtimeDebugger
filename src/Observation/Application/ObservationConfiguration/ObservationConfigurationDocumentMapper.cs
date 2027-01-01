using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.Screenshots;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Converts between the JSON shape of the configuration (the <see cref="ObservationSetDocument"/> family) and the configuration model of the Domain. The only owner of the schema knowledge.</summary>
/// <remarks>
/// JSON → Domain looks only at the shape (missing required fields, the shape of `wait.ms`). The contract of the values (kebab-case, the range of Wait, whether there is an anchor, empty rows) is judged by <see cref="ObservationConfigurationValidator"/>.
/// Domain → JSON keeps the rows in the order they were placed, and omits empty sections and the default <c>trace.locals</c> (capture).
/// </remarks>
internal static class ObservationConfigurationDocumentMapper
{
    public const string InfiniteWait = "infinite";

    public static ObservationSetDocument ToDocument(ObservationSet set)
        => new(
            set.Name,
            set.Note,
            set.Rows.Count == 0 ? null : [.. set.Rows.Select(ToDocument)]);

    public static ObservationSetRowDocument ToDocument(ObservationSetRow row)
        => new(
            row.ProjectStableKey,
            row.StatementId,
            row.Trace is not { } trace
                ? null
                : new TraceDocument(
                    trace.Enabled,
                    trace.WatchExpressions.Count == 0 ? null : [.. trace.WatchExpressions.Select(ToDocument)],
                    trace.RecordLocals ? null : false),
            row.Wait is not { } wait
                ? null
                : new WaitDocument(wait == Timeout.InfiniteTimeSpan
                    ? JsonSerializer.SerializeToElement(InfiniteWait)
                    : JsonSerializer.SerializeToElement((long)wait.TotalMilliseconds)),
            row.Note,
            row.Anchor is not { } anchor ? null : new StatementAnchorDocument(anchor.File, anchor.Method, anchor.Text, anchor.Occurrence));

    /// <summary>Does not write numbers equal to the default, or an <c>extent</c> that became empty.</summary>
    public static WatchExpressionDocument ToDocument(WatchExpression watchExpression)
    {
        var written = watchExpression.Normalized();
        return new(
            written.Expression,
            written.HasDefaultExtent ? null : new Public.Inspect.TraceValueExtent(written.Depth, written.Elements, written.Chars),
            written.Steps);
    }

    public static ScreenshotDocument ToDocument(ScreenshotEntry entry)
        => new(
            ScreenshotTargetNames.Of(entry.Target),
            entry.Window == null ? null : new WindowSelectorDocument(entry.Window.TitleContains, entry.Window.ProcessName),
            entry.Note,
            entry.LongEdge);

    /// <summary>Key of the project → JSON shape of the `Screenshot` (in ascending ordinal order of Key). null if there are none (empty sections are omitted).</summary>
    public static IReadOnlyDictionary<string, ScreenshotDocument>? ToDocuments(IReadOnlyDictionary<string, ScreenshotEntry> screenshots)
        => screenshots.Count == 0
            ? null
            : new SortedDictionary<string, ScreenshotDocument>(
                screenshots.ToDictionary(pair => pair.Key, pair => ToDocument(pair.Value)), StringComparer.Ordinal);

    /// <summary>Reads a whole set. If the shape is broken, returns false and the reason with its location. The id is passed in from the file name or the URL.</summary>
    public static bool TryToSet(
        string setId,
        ObservationSetDocument document,
        [NotNullWhen(true)] out ObservationSet? set,
        [NotNullWhen(false)] out string? error)
    {
        set = null;
        var location = ObservationConfigurationValidator.SetLocation(setId);

        var rows = new List<ObservationSetRow>();
        foreach (var (row, index) in (document.Rows ?? []).Select((entry, index) => (entry, index)))
        {
            if (!TryToRow(row?.Project, row?.StatementId, row, $"{location}.rows[{index}]", out var entry, out error))
            {
                return false;
            }

            rows.Add(entry);
        }

        set = new ObservationSet(setId, document.Name ?? setId, rows, document.Note);
        error = null;
        return true;
    }

    /// <summary>Reads one row. The project and statement are passed in from the body or the caller (URL).</summary>
    public static bool TryToRow(
        string? projectStableKey,
        int? statementId,
        ObservationSetRowDocument? document,
        string location,
        [NotNullWhen(true)] out ObservationSetRow? row,
        [NotNullWhen(false)] out string? error)
    {
        row = null;
        if (document == null || projectStableKey == null || statementId == null)
        {
            error = $"{location}: project and statementId are required";
            return false;
        }

        TraceIntent? trace = null;
        if (document.Trace is { } traceDocument)
        {
            if ((traceDocument.Expressions ?? []).Any(watchExpression => watchExpression?.Expression == null))
            {
                error = $"{location}.trace.expressions: each entry must be an object with \"expression\"";
                return false;
            }

            trace = new TraceIntent(
                traceDocument.Enabled ?? true,
                [.. (traceDocument.Expressions ?? []).Select(watchExpression => new WatchExpression(
                    watchExpression.Expression!, watchExpression.Extent?.Depth, watchExpression.Extent?.Elements, watchExpression.Extent?.Chars, watchExpression.Steps).Normalized())],
                traceDocument.Locals ?? true);
        }

        TimeSpan? wait = null;
        if (document.Wait is { } waitDocument)
        {
            if (waitDocument.Ms is not { } ms || !TryReadWait(ms, out var read))
            {
                error = $"{location}.wait.ms: must be an integer (milliseconds) or \"{InfiniteWait}\"";
                return false;
            }

            wait = read;
        }

        StatementAnchor? anchor = null;
        if (document.Anchor is { } anchorDocument)
        {
            if (anchorDocument.File == null || anchorDocument.Method == null || anchorDocument.Text == null || anchorDocument.Occurrence == null)
            {
                error = $"{location}.anchor: file, method, text and occurrence are required";
                return false;
            }

            anchor = new StatementAnchor(
                StatementAnchor.NormalizeFile(anchorDocument.File),
                anchorDocument.Method,
                StatementAnchor.NormalizeText(anchorDocument.Text),
                anchorDocument.Occurrence.Value);
        }

        row = new ObservationSetRow(projectStableKey, statementId.Value, trace, wait, anchor, document.Note);
        error = null;
        return true;
    }

    /// <summary>Reads one `Screenshot`. The Key of the project is passed in from the dictionary key or the caller (URL).</summary>
    /// <remarks>
    /// Looks only at the shape here (required fields, the spelling of the target, the lexical form of the selector, the range of the long edge). `titleContains` of `window` is
    /// a lexical contract of <see cref="WindowSelector"/>, so a value from which the VO cannot be created is rejected here with its location.
    /// The combination of target and selector (such as a selector given to `process`) is judged by <see cref="ObservationConfigurationValidator"/>.
    /// </remarks>
    public static bool TryToScreenshot(
        string? projectStableKey,
        ScreenshotDocument? document,
        string location,
        [NotNullWhen(true)] out ScreenshotEntry? entry,
        [NotNullWhen(false)] out string? error)
    {
        entry = null;
        if (document == null || projectStableKey == null || document.Target == null)
        {
            error = $"{location}: project and target are required";
            return false;
        }

        if (!ScreenshotTargetNames.TryParse(document.Target, out var target))
        {
            error = $"{location}.target: must be one of {ScreenshotTargetNames.All}";
            return false;
        }

        WindowSelector? window = null;
        if (document.Window is { } selector)
        {
            if (!WindowSelector.IsValidTitleContains(selector.TitleContains))
            {
                error = $"{location}.window.titleContains: must be a non-empty string";
                return false;
            }

            window = new WindowSelector(selector.TitleContains!, selector.ProcessName);
        }

        if (!ScreenshotEncodingOptions.IsValidLongEdge(document.LongEdge))
        {
            error = $"{location}.longEdge: must be between {ScreenshotEncodingOptions.MinLongEdgePixels} and {ScreenshotEncodingOptions.MaxLongEdgePixels}";
            return false;
        }

        entry = new ScreenshotEntry(projectStableKey, target, window, document.Note, document.LongEdge);
        error = null;
        return true;
    }

    private static bool TryReadWait(JsonElement waitMs, out TimeSpan wait)
    {
        switch (waitMs.ValueKind)
        {
            case JsonValueKind.Number when waitMs.TryGetInt64(out var milliseconds):
                wait = TimeSpan.FromMilliseconds(milliseconds);
                return true;
            case JsonValueKind.String when waitMs.GetString() == InfiniteWait:
                wait = Timeout.InfiniteTimeSpan;
                return true;
            default:
                wait = default;
                return false;
        }
    }
}
