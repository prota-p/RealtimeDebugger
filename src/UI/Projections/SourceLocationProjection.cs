using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.UI.State.Observation;

namespace RealtimeDebugger.UI.Projections;

/// <summary>The authority of the source that Code draws.</summary>
public enum SourceAuthority
{
    /// <summary>The source at the build time of the run (the Build Snapshot). The authoritative one to display.</summary>
    Snapshot,

    /// <summary>The source on the current disk. The substitute when the snapshot does not have the file; the notice bar says it is not the source at build time.</summary>
    Disk,

    /// <summary>There is no source to draw (the snapshot does not have the file, and there is no root on the current disk either. Recording does not fall back to the current disk).</summary>
    Absent,
}

/// <summary>The reason the lines of the selected file cannot be drawn (kept separate from "no file is selected").</summary>
public enum SourceUnavailable
{
    /// <summary>There is no file at the path to read.</summary>
    NotFound,

    /// <summary>The file exists but cannot be read (IO failure, permissions).</summary>
    Unreadable,

    /// <summary>It was read but has no lines.</summary>
    Empty,

    /// <summary>The location of the file the Map points to cannot be resolved (happens only by an inconsistency of RTD itself).</summary>
    Unlocatable,
}

/// <summary>The location of the file to read, and its authority and drift.</summary>
public sealed record SourceLocation(string Path, SourceAuthority Authority, SourceDrift Drift);

/// <summary>
/// The mapping from the Observation State Store (the location of a project's source) + the file index → the path to read and its authority.
/// </summary>
/// <remarks>
/// ui/overview.md「表示するソースコードの意味論」: what Code draws is "the code at the build time of the run of the Focus", not the current working copy.
/// Falls back to the current disk only when the snapshot does not have the file's source of that time (no snapshot, or part of it is missing), and then never hides that it is not the source at build time, nor the drift
/// (silent mismatch is forbidden). If there is no root on the current disk (Recording), does not fall back and says "absent".
/// </remarks>
internal static class SourceLocationProjection
{
    /// <summary>Null if the file index is outside the range of the Map, or the relative path does not stay under the folder (the snapshot, the project folder).</summary>
    /// <remarks>The relative path is a value of the Map (in Recording, the included Map that people passed around), so it is assembled through <see cref="ContainedPath"/>.</remarks>
    public static SourceLocation? Resolve(RunProjectState project, int fileIndex)
    {
        var fileMappings = project.InstrumentationMap.FileMappings;
        if ((uint)fileIndex >= (uint)fileMappings.Count)
        {
            return null;
        }

        var relativePath = fileMappings[fileIndex].FileRelativePath;
        var drift = project.SourceDriftOf(fileIndex);

        if (project.BuildSnapshotDirectory is { } snapshotDirectory && project.IsInBuildSnapshot(fileIndex))
        {
            var snapshotRoot = System.IO.Path.Combine(snapshotDirectory, InstrumentationMapFile.SourceSnapshotDirectoryName);
            return ContainedPath.TryCombine(snapshotRoot, relativePath, out var snapshotPath)
                ? new SourceLocation(snapshotPath, SourceAuthority.Snapshot, drift)
                : null;
        }

        // Cannot draw without a root on the current disk (Recording, or provisional because a tick arrived first). Replaced when the registration arrives.
        if (project.ProjectRootPath.Length == 0)
        {
            return new SourceLocation(string.Empty, SourceAuthority.Absent, drift);
        }

        return ContainedPath.TryCombine(project.ProjectRootPath, relativePath, out var diskPath)
            ? new SourceLocation(diskPath, SourceAuthority.Disk, drift)
            : null;
    }
}
