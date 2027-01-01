namespace RealtimeDebugger.UI.State.Observation;

/// <summary>For one file, whether the source on the current disk has drifted from build time (the hash in the Map).</summary>
public enum SourceDrift
{
    None,

    /// <summary>The contents on disk do not match build time (edited after the build).</summary>
    Modified,

    /// <summary>The file on disk cannot be read (deleted, moved, a debuggee on another machine, etc.). Cannot be compared.</summary>
    Unreadable,

    /// <summary>There is no build-time hash, so it cannot be compared ("unknown", not "no drift").</summary>
    Unverifiable,
}

/// <summary>Copy of the facts Observation has at registration about where the source of a project is.</summary>
/// <param name="RootPath">Project root on the current disk (empty if registration has not arrived).</param>
/// <param name="BuildSnapshotDirectory">Storage location of the Build Snapshot already taken in. null if there is none (a build artifact without a source-snapshot, output disabled, not taken in yet).</param>
/// <param name="Drifts">Drift between the current disk and the build-time hashes (per relative file path).</param>
/// <param name="NotInSnapshot">Files of the Map whose source of that time is not in the Build Snapshot (relative file paths). null means "nothing is missing".</param>
/// <param name="IsSnapshotStateUnknown">The state of the snapshot cannot be read (the state file in the Recording is absent or corrupted). Which files are missing is unknown.</param>
internal sealed record ProjectSourceSnapshot(
    string RootPath,
    string? BuildSnapshotDirectory,
    IReadOnlyList<SourceFileDriftSnapshot> Drifts,
    IReadOnlyList<string>? NotInSnapshot = null,
    bool IsSnapshotStateUnknown = false)
{
    /// <summary>When a tick arrived before registration and Observation does not have the project yet either. Replaced with facts as soon as registration arrives.</summary>
    public static readonly ProjectSourceSnapshot Unknown = new(string.Empty, null, []);
}

internal readonly record struct SourceFileDriftSnapshot(string FileRelativePath, SourceDrift Kind);
