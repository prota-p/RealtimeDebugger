namespace RealtimeDebugger.Protocol.InstrumentationMap;

/// <summary>File names and embedded resource names of the Instrumentation Map and the build snapshot. Shared by writers and readers as part of the file contract.</summary>
/// <remarks>
/// The writers are Transformation (embedding into the DLL) and Observation (builds of the session and of Recordings); the readers are Instrumentation (looks it up as an embedded resource) and
/// Observation (the files in builds). If the two sides diverge, reading and writing break silently, so the names must not be defined anywhere but here.
/// </remarks>
public static class InstrumentationMapFile
{
    public const string Name = "ProjectInstrumentationMap.json";

    /// <summary>Resource name of the Map (gzipped JSON) embedded in the DLL. Also serves as the mark that the DLL is instrumented.</summary>
    public const string EmbeddedMapResourceName = Name + ".gz";

    /// <summary>Name of the directory that holds the build snapshot (the build-time copy of the instrumented source). Placed next to the Map file in builds of the session and of Recordings.</summary>
    public const string SourceSnapshotDirectoryName = "source-snapshot";

    /// <summary>Resource name of the build snapshot (<see cref="SourceSnapshotArchive"/>) embedded in the DLL. Absent from builds that turned embedding off.</summary>
    public const string EmbeddedSourceSnapshotResourceName = SourceSnapshotDirectoryName + ".zip";
}
