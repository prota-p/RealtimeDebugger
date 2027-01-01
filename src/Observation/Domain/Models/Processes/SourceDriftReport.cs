using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Drift between "the source on the current disk" and "the source at build time (the hashes in the Map)", detected at registration.</summary>
/// <remarks>
/// With zero drift, Drifts is empty (files that cannot be verified are also listed, as <see cref="SourceDriftKind.Unverifiable"/>).
/// The hashes tied to the build are the authority, and the disk is "the present intent" (recording.md「ビルドスナップショット」).
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
public sealed record SourceDriftReport(Guid BuildId, DateTimeOffset CheckedAt, IReadOnlyList<SourceFileDrift> Drifts);

/// <summary>Drift of one file.</summary>
/// <param name="FileRelativePath">Relative path within the project.</param>
/// <param name="Kind">Kind of drift.</param>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public sealed record SourceFileDrift(string FileRelativePath, SourceDriftKind Kind);

/// <summary>Kind of drift.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum SourceDriftKind
{
    /// <summary>The contents on disk do not match the build-time hash (edited after the build).</summary>
    Modified,

    /// <summary>The file on disk cannot be read (deleted, moved, a debuggee on another machine, etc.). Copied as the fact that it cannot be verified.</summary>
    Unreadable,

    /// <summary>Cannot be verified because there is no build-time hash ("unknown", not "no drift").</summary>
    Unverifiable,
}
