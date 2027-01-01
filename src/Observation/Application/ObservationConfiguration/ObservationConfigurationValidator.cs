using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Public.ObservationConfiguration;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>Input validation of an Observation Set. Makes only the judgments that do not depend on a build (lexical form, range, whether there is an anchor), and returns the reasons per row (enum + location).</summary>
/// <remarks>
/// Whether the statement is in the build and whether the anchor matches (Unbound), and duplicate rows and inconsistent waits (Invalid), are handled by binding. The caller has already added the anchors before validation.
/// </remarks>
internal static class ObservationConfigurationValidator
{
    public static IReadOnlyList<ObservationConfigurationValidationError> Validate(ObservationSet set)
    {
        ArgumentNullException.ThrowIfNull(set);

        var errors = new List<ObservationConfigurationValidationError>();
        var setLocation = SetLocation(set.Id);

        if (!IsKebabCase(set.Id))
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.InvalidEntryId, setLocation, set.Id));
        }

        if (string.IsNullOrWhiteSpace(set.Name))
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.MissingName, setLocation, null));
        }

        for (var i = 0; i < set.Rows.Count; i++)
        {
            ValidateRow(set.Rows[i], $"{setLocation}.rows[{i}]", errors);
        }

        return errors;
    }

    /// <summary>Input validation of one `Screenshot`. The combination of targets is a lexical contract that depends on neither the build nor the run.</summary>
    public static IReadOnlyList<ObservationConfigurationValidationError> Validate(ScreenshotEntry screenshot)
    {
        ArgumentNullException.ThrowIfNull(screenshot);

        var errors = new List<ObservationConfigurationValidationError>();
        var location = ScreenshotLocation(screenshot.ProjectStableKey);
        ValidateProjectStableKey(screenshot.ProjectStableKey, location, errors);
        if (!ScreenshotEntry.IsValidTarget(screenshot.Target, screenshot.Window))
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.InvalidScreenshotTarget, location, screenshot.Target.ToString()));
        }

        return errors;
    }

    /// <summary>Input validation of the whole configuration (the load at startup).</summary>
    public static IReadOnlyList<ObservationConfigurationValidationError> Validate(AcceptedObservationConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return [.. configuration.Sets.Values.SelectMany(set => Validate(set)), .. configuration.Screenshots.Values.SelectMany(screenshot => Validate(screenshot))];
    }

    public static string SetLocation(string setId) => $"sets['{setId}']";

    public static string ScreenshotLocation(string projectStableKey) => $"screenshots['{projectStableKey}']";

    public static string RowLocation(string setId, string projectStableKey, int statementId)
        => $"{SetLocation(setId)}.rows['{projectStableKey}', {statementId}]";

    public static bool IsKebabCase(string? id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        foreach (var ch in id)
        {
            if (ch is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-'))
            {
                return false;
            }
        }

        return true;
    }

    // The ranges are the same as for an Inspect request (reject instead of clamping; never round silently)
    private static void ValidateExtent(WatchExpression watchExpression, string location, List<ObservationConfigurationValidationError> errors)
    {
        Check(watchExpression.Depth, 0, Public.Inspect.TraceValueExtent.MaxDepth, "extent.depth", ObservationConfigurationValidationErrorKind.InvalidExtent);
        Check(watchExpression.Elements, 0, Public.Inspect.TraceValueExtent.MaxElements, "extent.elements", ObservationConfigurationValidationErrorKind.InvalidExtent);
        Check(watchExpression.Chars, 1, Public.Inspect.TraceValueExtent.MaxChars, "extent.chars", ObservationConfigurationValidationErrorKind.InvalidExtent);
        Check(watchExpression.Steps, 1, Public.ControlApi.InspectCommandRequest.MaxSteps, "steps", ObservationConfigurationValidationErrorKind.InvalidSteps);

        void Check(int? value, int min, int max, string field, ObservationConfigurationValidationErrorKind kind)
        {
            if (value is { } number && (number < min || number > max))
            {
                errors.Add(new(kind, $"{location}.{field}", $"{number} (must be between {min} and {max})"));
            }
        }
    }

    private static void ValidateRow(ObservationSetRow row, string location, List<ObservationConfigurationValidationError> errors)
    {
        ValidateProjectStableKey(row.ProjectStableKey, location, errors);

        if (row.StatementId < 0)
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.InvalidStatementId, location, row.StatementId.ToString()));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var watchExpressions = row.Trace?.WatchExpressions ?? [];
        for (var j = 0; j < watchExpressions.Count; j++)
        {
            var expression = watchExpressions[j].Expression;
            var expressionLocation = $"{location}.trace.expressions[{j}]";
            ValidateExtent(watchExpressions[j], expressionLocation, errors);

            // Semantic validation of expressions (parsing, type resolution) is the job of the compilation on the debuggee side, and its result returns asynchronously as compile feedback. Reject only empty and duplicate ones here.
            if (string.IsNullOrWhiteSpace(expression))
            {
                errors.Add(new(ObservationConfigurationValidationErrorKind.MissingExpression, expressionLocation, null));
            }
            else if (!seen.Add(expression))
            {
                errors.Add(new(ObservationConfigurationValidationErrorKind.DuplicateExpression, expressionLocation, expression));
            }
        }

        if (row.IsEmpty)
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.EmptyRow, location, "the row needs trace, wait or note"));
        }

        // Reject a Wait value that violates the contract instead of clamping it (never round silently).
        if (row.Wait is { } wait && !ObservationSetRow.IsValidWait(wait))
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.InvalidWait, location, $"{(long)wait.TotalMilliseconds}ms (a whole number of ms from 1 to {(long)ObservationSetRow.MaxFiniteWait.TotalMilliseconds}, or infinite)"));
        }

        if (row.Anchor is not { } anchor)
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.AnchorUnavailable, location, "the row has no anchor"));
        }
        else if (string.IsNullOrWhiteSpace(anchor.File) || anchor.Method == null || string.IsNullOrWhiteSpace(anchor.Text) || anchor.Occurrence < 0)
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.InvalidAnchor, $"{location}.anchor", null));
        }
    }

    private static void ValidateProjectStableKey(string projectStableKey, string location, List<ObservationConfigurationValidationError> errors)
    {
        if (!ProjectStableKeyContract.IsValidObservationConfigurationValue(projectStableKey))
        {
            errors.Add(new(ObservationConfigurationValidationErrorKind.InvalidProjectStableKey, location, projectStableKey));
        }
    }
}
