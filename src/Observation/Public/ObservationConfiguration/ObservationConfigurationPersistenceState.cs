namespace RealtimeDebugger.Observation.Public.ObservationConfiguration;

/// <summary>Synchronization state with the Observation Set files. The folder that holds the files, and the most recent remaining read / write failure.</summary>
/// <remarks>A failure does not change the Observation Configuration in memory (with a broken file it starts with zero configuration, and on a write failure the SoT is kept). The failure is cleared when the next write succeeds.</remarks>
/// <param name="DirectoryPath">Absolute path of the folder that holds the Observation Set files (one file per set). null if there is no output location (`.rtd/`) and nothing is persisted.</param>
/// <param name="LastFailure">Most recent read / write failure. null means healthy. Cleared when the next write succeeds.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationPersistenceState(
    string? DirectoryPath,
    ObservationConfigurationPersistenceFailure? LastFailure)
{
    public static readonly ObservationConfigurationPersistenceState Disabled = new(null, null);

    /// <summary>`RtdRootPath` is given and persistence is running.</summary>
    public bool IsEnabled => DirectoryPath != null;
}

/// <summary>One persistence failure.</summary>
/// <param name="Kind">Whether it was a read or a write.</param>
/// <param name="Message">Reason for the failure (exception message).</param>
/// <param name="OccurredAt">Real time of the failure.</param>
[Governance.ExternalShape]
public sealed record ObservationConfigurationPersistenceFailure(
    ObservationConfigurationPersistenceFailureKind Kind,
    string Message,
    DateTimeOffset OccurredAt);

[Governance.ExternalShape]
public enum ObservationConfigurationPersistenceFailureKind
{
    /// <summary>Reading at startup failed (corrupt file, invalid content, read error). Started with zero configuration.</summary>
    Load,

    /// <summary>Writing a change failed (permissions, disk). The configuration in memory stays as is.</summary>
    Save,
}
