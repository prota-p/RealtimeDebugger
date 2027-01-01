using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.UI.State.Focus;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The depth of filtering Trace Log by place (how finely to filter, within the place of the Focus). The pane remembers it.</summary>
public enum TraceLogPlaceDepth
{
    /// <summary>No filtering.</summary>
    All,
    Project,
    File,
    Method,
    Statement,
}

/// <summary>One level of the place breadcrumb (what the Focus points to).</summary>
/// <param name="Text">The text of the level (project name, file name, short method name, line number).</param>
/// <param name="Title">The full text shown on hover (the file's relative path, the method's full name).</param>
public sealed record TraceLogPlaceCrumb(TraceLogPlaceDepth Depth, string Text, string Title);

/// <summary>The Focus and the filter depth remembered by the pane → the filter and breadcrumb of Trace Log. Pure functions.</summary>
internal static class TraceLogCrumbsProjection
{
    /// <summary>The levels of the place breadcrumb. As far as the Focus has them (project → file → method → statement).</summary>
    public static IReadOnlyList<TraceLogPlaceCrumb> Places(RunState? run, FocusState focus, Func<int, string> lineText)
    {
        var crumbs = new List<TraceLogPlaceCrumb>(4);
        if (run is null || focus.BuildId is not { } buildId || run.FindProject(buildId) is not { } project)
        {
            return crumbs;
        }

        crumbs.Add(new TraceLogPlaceCrumb(TraceLogPlaceDepth.Project, project.ProjectName, project.ProjectName));
        var map = project.InstrumentationMap;
        if (focus.FileIndex is not { } fileIndex || (uint)fileIndex >= (uint)map.FileMappings.Count)
        {
            return crumbs;
        }

        var file = map.FileMappings[fileIndex];
        crumbs.Add(new TraceLogPlaceCrumb(TraceLogPlaceDepth.File, Path.GetFileName(file.FileRelativePath), file.FileRelativePath));
        if (MethodIndexOf(run, focus) is { } methodIndex && (uint)methodIndex < (uint)file.MethodMappings.Count)
        {
            var method = file.MethodMappings[methodIndex].MethodName;
            crumbs.Add(new TraceLogPlaceCrumb(
                TraceLogPlaceDepth.Method, MethodDisplayName.Shorten(method, MethodDisplayName.SharedPrefixLength(file.MethodMappings)), method));
        }

        if (focus.StatementId is { } statementId && (uint)statementId < (uint)map.StatementMappings.Count)
        {
            var line = lineText(map.StatementMappings[statementId].Span.StartLine);
            crumbs.Add(new TraceLogPlaceCrumb(TraceLogPlaceDepth.Statement, line, line));
        }

        return crumbs;
    }

    /// <summary>The method of the Focus. When the Focus points to a statement, the method of that statement (the Focus never holds a statement and a method at the same time).</summary>
    public static int? MethodIndexOf(RunState? run, FocusState focus)
    {
        if (focus.MethodIndex is not null || focus.StatementId is not { } statementId)
        {
            return focus.MethodIndex;
        }

        var statements = focus.BuildId is { } buildId ? run?.FindProject(buildId)?.InstrumentationMap.StatementMappings : null;
        return statements is not null && (uint)statementId < (uint)statements.Count ? statements[statementId].MethodId : null;
    }

    /// <summary>The depth actually used for filtering. When the Focus does not reach that depth, the finest level the Focus has.</summary>
    public static TraceLogPlaceDepth Effective(TraceLogPlaceDepth chosen, IReadOnlyList<TraceLogPlaceCrumb> places)
    {
        var deepest = places.Count == 0 ? TraceLogPlaceDepth.All : places[^1].Depth;
        return chosen < deepest ? chosen : deepest;
    }

    /// <summary>The filter with the place of the Focus cut at the level of <paramref name="depth"/>. The filter by set is <paramref name="set"/> (null for no filtering).</summary>
    public static TraceLogFilter Filter(RunState? run, FocusState focus, TraceLogPlaceDepth depth, TraceLogSetFilter? set) => new(
        depth >= TraceLogPlaceDepth.File ? focus.FileIndex : null,
        depth >= TraceLogPlaceDepth.Method ? MethodIndexOf(run, focus) : null,
        depth >= TraceLogPlaceDepth.Statement ? focus.StatementId : null,
        depth >= TraceLogPlaceDepth.Project ? focus.BuildId : null,
        set);

    /// <summary>The filter by the current set. The material is the same as for the off mark of the gutter (the rows of the current set, looked up by statement number per project).</summary>
    public static TraceLogSetFilter SetFilter(RunState run, ObservationConfigurationSnapshot snapshot)
    {
        var rowsByBuild = new Dictionary<Guid, IReadOnlyDictionary<int, ObservationSetRow>>();
        foreach (var project in run.Projects)
        {
            rowsByBuild[project.BuildId] = GutterIntent.Of(snapshot.Accepted, project.InstrumentationMap.ProjectStableKey).RowsByStatement;
        }

        return new TraceLogSetFilter(snapshot.Revision, rowsByBuild);
    }
}
