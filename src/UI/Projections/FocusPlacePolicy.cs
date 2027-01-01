using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The result of resolving the place of the Focus in a run (the identity of the project and file, and their names).</summary>
/// <param name="ProjectStableKey">The name of the project. Null for a project without a key (outside `.rtd/`).</param>
/// <param name="FileRelativePath">The name of the file (a relative path separated by `/`). Null if the file is not resolved.</param>
internal sealed record FocusPlaceBinding(Guid BuildId, int? FileIndex, string? ProjectStableKey, string? FileRelativePath);

/// <summary>The place the Focus is waiting for (there is a build, but the run of the Focus does not have that project). Holds the names if known.</summary>
public sealed record FocusPlaceWait(string? ProjectStableKey, string? FileRelativePath);

/// <summary>
/// Resolves the place of the Focus with what the run of the Focus has (ui/focus-place.md「場所の特定」). Whatever transition changes the run or the read source, this is the one way of resolving.
/// "When it is evaluated and who rewrites the Focus" belongs to the invisible pane (<c>FocusPlacePolicyPane</c>).
/// </summary>
internal static class FocusPlacePolicy
{
    /// <summary>
    /// If the build of the Focus is in the run, as is (same Map, so indexes are valid). Without a file index but with a relative path, looks up the file by path.
    /// Otherwise, moves to the project with the same name only when there is exactly one (looks up the file by path; method and statement are not copied to another build).
    /// If neither, null (waits. The Focus is not rewritten).
    /// </summary>
    public static FocusPlaceBinding? Resolve(RunState run, Guid? buildId, int? fileIndex, string? projectStableKey, string? fileRelativePath)
    {
        if (buildId is { } sameBuild && run.FindProject(sameBuild) is { } project)
        {
            var files = project.InstrumentationMap.FileMappings;
            var index = fileIndex is { } known
                ? (uint)known < (uint)files.Count ? fileIndex : null
                : FindFile(project, fileRelativePath);
            return new FocusPlaceBinding(sameBuild, index, KeyOf(project), index is { } file ? PathOf(project, file) : null);
        }

        // Projects without a key are not regarded as the same project by the match of empty keys (they connect only by BuildId).
        if (string.IsNullOrEmpty(projectStableKey))
        {
            return null;
        }

        RunProjectState? named = null;
        foreach (var candidate in run.Projects)
        {
            if (candidate.InstrumentationMap.ProjectStableKey != projectStableKey)
            {
                continue;
            }

            if (named is not null)
            {
                // Two or more builds with the same name (never guess when ambiguous).
                return null;
            }

            named = candidate;
        }

        if (named is null)
        {
            return null;
        }

        var namedFile = FindFile(named, fileRelativePath);
        return new FocusPlaceBinding(named.BuildId, namedFile, projectStableKey, namedFile is { } found ? PathOf(named, found) : null);
    }

    /// <summary>
    /// Looks up the names of an identity (build and file index) from the Map of any run in the read source (the Map of the same BuildId is the same in every run).
    /// If the run changes right after a place is selected, the run of the Focus lacks the build and there are no names either. Used then to look them up from the Map of the run it was selected in.
    /// Null if no run has the build.
    /// </summary>
    public static (string? ProjectStableKey, string? FileRelativePath)? NameOf(IObservationRuns source, Guid buildId, int? fileIndex)
    {
        foreach (var run in source.Runs)
        {
            if (run.FindProject(buildId) is { } project)
            {
                var inRange = fileIndex is { } index && (uint)index < (uint)project.InstrumentationMap.FileMappings.Count;
                return (KeyOf(project), inRange ? PathOf(project, fileIndex!.Value) : null);
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the Focus is waiting for a place (ui/focus-place.md「待っている場所の表示」). When the Focus points to a project (a build, or a name without a build) and
    /// the run of the Focus does not have that project. Not decided by whether there is a file index (a wait started from a Focus Link has no index). Null if not waiting.
    /// </summary>
    public static FocusPlaceWait? WaitingOf(RunState? run, Guid? buildId, string? projectStableKey, string? fileRelativePath)
    {
        var missing = buildId is { } build ? run?.FindProject(build) is null : projectStableKey is not null;
        return missing ? new FocusPlaceWait(projectStableKey, fileRelativePath) : null;
    }

    /// <summary>Normalizes a relative path of the Map to the form of a name (separated by `/`) (the Map keeps the separators of the OS that wrote it).</summary>
    public static string NormalizePath(string path) => path.Replace('\\', '/');

    private static string? KeyOf(RunProjectState project) =>
        project.InstrumentationMap.ProjectStableKey is { Length: > 0 } key ? key : null;

    private static string PathOf(RunProjectState project, int fileIndex) =>
        NormalizePath(project.InstrumentationMap.FileMappings[fileIndex].FileRelativePath);

    private static int? FindFile(RunProjectState project, string? fileRelativePath)
    {
        if (fileRelativePath is null)
        {
            return null;
        }

        var files = project.InstrumentationMap.FileMappings;
        for (var i = 0; i < files.Count; i++)
        {
            if (string.Equals(NormalizePath(files[i].FileRelativePath), fileRelativePath, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }
}
