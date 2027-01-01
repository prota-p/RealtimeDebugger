namespace RealtimeDebugger.Observation.Application.ObservationConfiguration;

/// <summary>
/// Layout of the configuration files. Everything of the observation configuration is under `.rtd/config/observation/`:
/// `sets/&lt;id&gt;.json` is one file per set, `current-set.json` and `screenshots.json` are the configuration outside the sets.
/// </summary>
internal static class ObservationConfigurationFileLayout
{
    public const string RtdDirectoryName = ".rtd";
    public const string ConfigDirectoryName = "config";
    public const string ObservationDirectoryName = "observation";
    public const string SetsDirectoryName = "sets";
    public const string SetFileExtension = ".json";
    public const string CurrentSetFileName = "current-set.json";
    public const string ScreenshotsFileName = "screenshots.json";

    public static string ResolveSetsDirectory(string rtdDirectory)
        => Path.Combine(rtdDirectory, ConfigDirectoryName, ObservationDirectoryName, SetsDirectoryName);

    /// <summary>File that says which set is the current set.</summary>
    public static string ResolveCurrentSetFilePath(string rtdDirectory)
        => Path.Combine(rtdDirectory, ConfigDirectoryName, ObservationDirectoryName, CurrentSetFileName);

    /// <summary>File of the `Screenshot` of each project.</summary>
    public static string ResolveScreenshotsFilePath(string rtdDirectory)
        => Path.Combine(rtdDirectory, ConfigDirectoryName, ObservationDirectoryName, ScreenshotsFileName);

    /// <summary>The id is kebab-case (already validated as input), so it does not point outside the folder.</summary>
    public static string SetFilePath(string setsDirectory, string setId)
        => Path.Combine(setsDirectory, setId + SetFileExtension);
}
