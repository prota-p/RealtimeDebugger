using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.Screenshots;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Tests.Fixtures.Observation;

/// <summary>Helpers for building Observation Sets (the intent) concisely in tests.</summary>
internal static class ObservationConfigurationTestData
{
    /// <summary>The anchor for tests that do not apply to a build (that look only at input validation and the registry). The file and method name match nothing.</summary>
    public static readonly StatementAnchor AnyAnchor = new("Any.cs", "Any.Method()", "statement();", 0);

    /// <summary>The anchor that matches every statement of a project built with <see cref="ObservedProcessBuilder.WithProject(Guid, int, string)"/> (the source is not delivered, so only the file and method name are compared).</summary>
    public static readonly StatementAnchor BuilderAnchor = new(ObservedProcessBuilder.DefaultFileRelativePath, ObservedProcessBuilder.DefaultMethodName, AnyAnchor.Text, 0);

    /// <summary>Sets the anchor of the row to <see cref="BuilderAnchor"/> (for tests that expect Bound with a project of the builder).</summary>
    public static ObservationSetRow OnBuilder(this ObservationSetRow row) => row with { Anchor = BuilderAnchor };

    public static AcceptedObservationConfiguration Accepted(params ObservationSet[] sets) => AcceptedObservationConfiguration.FromSets(sets);

    /// <summary>A configuration with <paramref name="current"/> as the current set (the other sets are only placed and do not run).</summary>
    public static AcceptedObservationConfiguration CurrentObservationConfiguration(ObservationSet current, params ObservationSet[] others)
        => AcceptedObservationConfiguration.FromSets([current, .. others], current.Id);

    public static ObservationSet Set(string id, params ObservationSetRow[] rows) => new(id, id, rows);

    /// <summary>The `default` set (where operations on the screen go).</summary>
    public static ObservationSet Default(params ObservationSetRow[] rows) => Set(ObservationSet.DefaultId, rows);

    /// <summary>A configuration that has only `Screenshot` entries (the set is an empty `default`).</summary>
    public static AcceptedObservationConfiguration Screenshots(params ScreenshotEntry[] screenshots) => AcceptedObservationConfiguration.FromSets([], screenshots: screenshots);

    /// <summary>A row that records values (with expressions).</summary>
    public static ObservationSetRow Row(string projectStableKey, int statementId, params string[] expressions)
        => new(projectStableKey, statementId, TraceIntent.Of(expressions), Wait: null, AnyAnchor);

    /// <summary>A row that only waits (records no values).</summary>
    public static ObservationSetRow WaitRow(string projectStableKey, int statementId, TimeSpan wait)
        => new(projectStableKey, statementId, Trace: null, wait, AnyAnchor);

    /// <summary>A row that records, without an anchor (the debugger adds it from the connected build when the row is placed; for integration tests with a real debuggee).</summary>
    public static ObservationSetRow Unanchored(string projectStableKey, int statementId, params string[] expressions)
        => Row(projectStableKey, statementId, expressions) with { Anchor = null };

    /// <summary>Sets the anchor of the row to that of the statement with the same number in the Map (a build without the text compares only the file and method name).</summary>
    public static ObservationSetRow On(this ObservationSetRow row, ProjectInstrumentationMap map) => row with { Anchor = AnchorOf(map, row.StatementId) };

    /// <summary>The anchor of the statement with that number in the Map (the text is a placeholder). <see cref="AnyAnchor"/> when the number is outside the Map.</summary>
    public static StatementAnchor AnchorOf(ProjectInstrumentationMap map, int statementId)
    {
        if ((uint)statementId >= (uint)map.StatementMappings.Count)
        {
            return AnyAnchor;
        }

        var statement = map.StatementMappings[statementId];
        var file = map.FileMappings[statement.FileId];
        return new StatementAnchor(
            StatementAnchor.NormalizeFile(file.FileRelativePath),
            file.MethodMappings[statement.MethodId].MethodName,
            AnyAnchor.Text,
            0);
    }

    /// <summary>One entry with the `window` target (partial match on a piece of the title).</summary>
    public static ScreenshotEntry WindowScreenshot(string projectStableKey, string titleContains, string? processName = null)
        => new(projectStableKey, ScreenshotTargetKind.Window, new WindowSelector(titleContains, processName));
}
