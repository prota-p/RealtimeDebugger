using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Whether the Build Snapshot (a copy of the source at build time + the Map) is complete. Source that is not in the snapshot cannot be read as "the code at that time".</summary>
/// <param name="Source">Whether the source in the snapshot is complete.</param>
/// <param name="Reason">The reason when the snapshot has no source at all or there is no snapshot. null when it is complete or partly missing.</param>
/// <param name="MissingSourceFiles">Files of the Map that are not in the snapshot (relative paths in the Map). Empty if complete.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record BuildSnapshotState(
    BuildSnapshotSource Source,
    BuildSnapshotMissingReason? Reason,
    IReadOnlyList<string> MissingSourceFiles)
{
    /// <summary>The snapshot is complete.</summary>
    public static readonly BuildSnapshotState Complete = new(BuildSnapshotSource.Complete, null, []);

    /// <summary>The state of the snapshot cannot be read (the state file in the Recording is absent or corrupt). Which files are missing is unknown.</summary>
    public static readonly BuildSnapshotState Unknown = new(BuildSnapshotSource.Unknown, null, []);

    /// <summary>There is no snapshot (it could not be imported, there is no output location, or it could not be bundled in the Recording). None of the files of the Map are in the snapshot.</summary>
    public static BuildSnapshotState NotAvailable(BuildSnapshotMissingReason reason, IReadOnlyList<string> mapFiles)
        => new(BuildSnapshotSource.NotAvailable, reason, mapFiles);
}

/// <summary>Whether the source in the snapshot is complete.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum BuildSnapshotSource
{
    /// <summary>All files of the Map are in the snapshot.</summary>
    Complete,

    /// <summary>There is a snapshot, but some files of the Map are missing (<see cref="BuildSnapshotState.MissingSourceFiles"/>).</summary>
    Partial,

    /// <summary>The Map was copied, but there is no copy of the source at all.</summary>
    Missing,

    /// <summary>There is no snapshot itself (including the Map).</summary>
    NotAvailable,

    /// <summary>The state of the snapshot cannot be read.</summary>
    Unknown,
}

/// <summary>Reason why the snapshot has no source at all or there is no snapshot.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum BuildSnapshotMissingReason
{
    /// <summary>The build did not embed the source (<c>RtdbEmbedSourceSnapshot=false</c>).</summary>
    NoSourceSnapshot,

    /// <summary>The received source was not accepted (the debuggee removed it because it did not fit in one message, entries outside the Map, the limits on count and size, or a corrupt zip).</summary>
    Rejected,

    /// <summary>The import failed (retried at the next registration of the same build).</summary>
    ImportFailed,

    /// <summary>There is no output location (`.rtd/`), so the snapshot cannot be stored.</summary>
    NoOutput,

    /// <summary>Freeze could not bundle the snapshot in the Recording.</summary>
    NotBundled,
}
