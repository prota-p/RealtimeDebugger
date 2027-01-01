using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using RealtimeDebugger.Observation.Application.ObservationConfiguration;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The single owner of the file layout of `.rtd/session/` (Execution Facts as Text).</summary>
/// <remarks>
/// <see cref="ExecutionActivityJsonlFormatter"/> / <see cref="TraceLogJsonlFormatter"/> /
/// <see cref="SessionManifestFormatter"/> own the schemas (record formats); this holds only the storage locations (assembly and interpretation of folder and file names).
/// Execution Facts are separated into folders by identity (run × BuildId), and placed in `runs/&lt;startTime_shortRunId&gt;/projects/&lt;folder of the Key&gt;/&lt;BuildId&gt;/…`.
/// The Key is the name by which facts are looked up, and is used only for the middle levels of the folder (configuration-persistence.md「観測事実の識別子と名前」).
/// </remarks>
internal static class SessionFileLayout
{
    /// <summary>Name of the `.rtd` directory. Shares the same root as Configuration as Text.</summary>
    public const string RtdDirectoryName = ObservationConfigurationFileLayout.RtdDirectoryName;

    public const string SessionDirectoryName = "session";

    /// <summary>Assembles the absolute path of `session/` from the `.rtd/` directory (<see cref="Public.RtdRootState.DirectoryPath"/>).</summary>
    public static string BuildSessionDirectory(string rtdDirectory) => Path.Combine(rtdDirectory, SessionDirectoryName);

    public const string RunsDirectoryName = "runs";

    public const string ExecutionActivityFileName = "execution-activity.jsonl";

    public const string SessionInfoFileName = "session-info.json";

    public const string RunInfoFileName = "run-info.json";

    public const string TraceLogDirectoryName = "trace-log";

    /// <summary>Folder for Build Snapshots (held deduplicated per BuildId; one copy for multiple runs of the same build).</summary>
    public const string BuildsDirectoryName = "builds";

    /// <summary>Name of a build folder. The exact key of the BuildId itself (lowercase GUID with hyphens; matches the notation in JSON and can be traced with grep).</summary>
    public static string BuildBuildDirectoryName(Guid buildId) => buildId.ToString("D");

    /// <summary>Name of a run folder (e.g. `20260828T085301Z_a1b2c3d4`). Humans can sort it by start time (UTC, second precision), and the first 8 hex digits of the run id make it unique.</summary>
    /// <remarks>The form is the first 8 characters of the "N" format. The time is in the ISO 8601 basic format, without `:`, which cannot be used in folder names.</remarks>
    public static string BuildRunDirectoryName(DateTimeOffset runStartedAt, Guid runId)
        => runStartedAt.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)
           + "_"
           + runId.ToString("N")[..8];

    /// <summary>Folder for `Screenshot`s (directly under the run; the screen belongs to the process, not to a project).</summary>
    public const string ScreenshotsDirectoryName = "screenshots";

    /// <summary>Index of the `Screenshot`s. The first row is meta, and the rest are frame rows and coverage rows.</summary>
    public const string ScreenshotIndexFileName = "screenshots.jsonl";

    /// <summary>Relative path from the session root to `screenshots/` under the run folder.</summary>
    public static string BuildRunScreenshotsRelativePath(string runDirectoryName)
        => Path.Combine(RunsDirectoryName, runDirectoryName, ScreenshotsDirectoryName);

    /// <summary>Folder for the Execution Node chunks (directly under the run; nodes are common to the run, and a parent may be a node of another project). The names and boundaries of the chunks are the same as trace-log.</summary>
    public const string ExecutionNodesDirectoryName = "execution-nodes";

    /// <summary>Relative path from the session root to `execution-nodes/` under the run folder.</summary>
    public static string BuildRunExecutionNodesRelativePath(string runDirectoryName)
        => Path.Combine(RunsDirectoryName, runDirectoryName, ExecutionNodesDirectoryName);

    /// <summary>Image file name of a `Screenshot Frame` (e.g. `tick-00001234.jpg`). A second one for the same tick overwrites the same name.</summary>
    public static string BuildScreenshotFileName(ulong tickSeq) => $"tick-{tickSeq:D8}.jpg";

    /// <summary>Thumbnail file name of a `Screenshot Frame` (e.g. `tick-00001234.thumb.jpg`).</summary>
    public static string BuildScreenshotThumbnailFileName(ulong tickSeq) => $"tick-{tickSeq:D8}.thumb.jpg";

    /// <summary>Folder that gathers the project folders under a run folder (not mixed with the per-run files `run-info.json` and `screenshots/`).</summary>
    public const string ProjectsDirectoryName = "projects";

    /// <summary>Key folder of the root project (Key `.`).</summary>
    public const string RootProjectDirectoryName = "_root";

    /// <summary>Key folder of a project without a key (outside `.rtd/`).</summary>
    public const string UnkeyedProjectDirectoryName = "_unkeyed";

    /// <summary>
    /// Makes the relative path from the run folder to the project folder (e.g. `projects/src/App/5a6b7c8d-…`; separated by `/`).
    /// The Key folder is the Key split into folders by its separators, <see cref="RootProjectDirectoryName"/> for the root Key `.`, and without a key
    /// <see cref="UnkeyedProjectDirectoryName"/>. The last level is the BuildId (written as in <see cref="BuildBuildDirectoryName"/>), so folders are separate per identity.
    /// false if the Key does not meet the contract (points outside).
    /// </summary>
    /// <remarks>The writer writes this value to `directory` of run-info and recording-info, and the reader uses it instead of assembling it from the name.</remarks>
    public static bool TryBuildRunProjectRelativePath(string projectStableKey, Guid buildId, [NotNullWhen(true)] out string? relativePath)
    {
        relativePath = null;
        string keyDirectory;
        if (projectStableKey.Length == 0)
        {
            keyDirectory = UnkeyedProjectDirectoryName;
        }
        else if (projectStableKey == ".")
        {
            keyDirectory = RootProjectDirectoryName;
        }
        else if (ProjectStableKeyContract.IsValidObservationConfigurationValue(projectStableKey))
        {
            keyDirectory = projectStableKey;
        }
        else
        {
            return false;
        }

        relativePath = ProjectsDirectoryName + "/" + keyDirectory + "/" + BuildBuildDirectoryName(buildId);
        return true;
    }

    /// <summary>
    /// Makes the absolute path of the project folder under a run folder, from the root of the session (or a Recording).
    /// false if the run folder name is not of the form of <see cref="BuildRunDirectoryName"/>, the folder is not under `projects/`, or it goes outside the root.
    /// </summary>
    /// <remarks>
    /// In a Recording, the folder is an untrusted value from recording-info.json, so it is assembled through <see cref="ContainedPath"/>.
    /// The writer makes the path only once per project (never calls this per tick).
    /// </remarks>
    public static bool TryResolveRunProjectDirectory(
        string root,
        string runDirectoryName,
        string? runProjectRelativePath,
        [NotNullWhen(true)] out string? projectDirectory)
    {
        projectDirectory = null;
        if (!IsRunDirectoryName(runDirectoryName)
            || runProjectRelativePath == null
            || !runProjectRelativePath.StartsWith(ProjectsDirectoryName + "/", StringComparison.Ordinal))
        {
            return false;
        }

        return ContainedPath.TryCombine(root, RunsDirectoryName + "/" + runDirectoryName + "/" + runProjectRelativePath, out projectDirectory);
    }

    /// <summary>Whether a run folder name is of the form of <see cref="BuildRunDirectoryName"/> (`yyyyMMddTHHmmssZ_` + 8 lowercase hex digits). Checked when accepting a name inside a Recording.</summary>
    public static bool IsRunDirectoryName(string? name)
    {
        // e.g. 20260828T085301Z_a1b2c3d4 (25 characters)
        if (name is not { Length: 25 } || name[8] != 'T' || name[15] != 'Z' || name[16] != '_')
        {
            return false;
        }

        for (var i = 0; i < 25; i++)
        {
            var valid = i switch
            {
                8 or 15 or 16 => true,
                < 16 => char.IsAsciiDigit(name[i]),
                _ => char.IsAsciiDigit(name[i]) || name[i] is >= 'a' and <= 'f',
            };
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Reads the tick from an image file name (the inverse of <see cref="BuildScreenshotFileName"/>). false if it is not of the form.</summary>
    public static bool TryParseScreenshotFileName(string? fileName, out ulong tickSeq)
        => TryParseTickFileName(fileName, ".jpg", out tickSeq);

    /// <summary>Reads the tick from a thumbnail file name (the inverse of <see cref="BuildScreenshotThumbnailFileName"/>). false if it is not of the form.</summary>
    public static bool TryParseScreenshotThumbnailFileName(string? fileName, out ulong tickSeq)
        => TryParseTickFileName(fileName, ".thumb.jpg", out tickSeq);

    private static bool TryParseTickFileName(string? fileName, string suffix, out ulong tickSeq)
    {
        tickSeq = 0;

        const string Prefix = "tick-";
        if (fileName == null
            || !fileName.StartsWith(Prefix, StringComparison.Ordinal)
            || !fileName.EndsWith(suffix, StringComparison.Ordinal))
        {
            return false;
        }

        // The writer zero-pads to 8 or more digits (D8). Anything other than digits (including `.thumb`) is not of the form.
        var digits = fileName.AsSpan(Prefix.Length, fileName.Length - Prefix.Length - suffix.Length);
        return digits.Length >= 8
               && digits.IndexOfAnyExceptInRange('0', '9') < 0
               && ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out tickSeq);
    }

    /// <summary>
    /// File name of a tick range chunk (e.g. `ticks-000000-000599.jsonl`). Zero-padded to 6 digits; beyond that, the number of digits grows.
    /// The start is the start of the grid for the first chunk of a tick grid, and the tick of the cut for a chunk cut by size (`ticks-000142-000599.jsonl`). The end is the end of the grid.
    /// </summary>
    public static string BuildTraceLogChunkFileName(ulong startTick, ulong endTickInclusive)
        => $"ticks-{startTick:D6}-{endTickInclusive:D6}.jsonl";
}
