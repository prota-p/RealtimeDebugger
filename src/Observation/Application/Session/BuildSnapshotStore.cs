using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>
/// Holds Build Snapshots (a copy of the build-time source + Map) in `session/builds/<BuildId>/`, deduplicated per BuildId, and
/// handles copying them to Recordings and matching hashes with the current disk (drift detection).
/// </summary>
/// <remarks>
/// Taken in at project registration (one copy for multiple runs of the same build), from the source zip that arrived at registration
/// (embedded in the instrumented DLL; <see cref="SourceSnapshotArchive"/> owns its form). The source on disk at registration is never read
/// (prevents the silent mismatch of saving edits made after the build as "the code at the time" — recording.md「ビルドスナップショット」).
/// The write order is "source copy → snapshot state (<see cref="BuildSnapshotFormatter"/>) → Map", and the Map file doubles as the completion marker.
/// The snapshot state (whether the source is complete; if not, which files are missing and why) is always written, and with source missing it never claims to be "complete".
/// The session is initialized at every host launch, so the state this debugger took in is also held in memory, and the next registration of the same build returns it.
/// </remarks>
internal sealed class BuildSnapshotStore(
    ILogger<BuildSnapshotStore> logger,
    DebuggerHostOptions options,
    IBuildSnapshotFileStore fileStore,
    TimeProvider timeProvider)
{
    private readonly ILogger<BuildSnapshotStore> _log = logger;

    // Protects: making concurrent imports of the same BuildId (simultaneous registration of multiple runs) happen once, and reads and writes of _imported.
    private readonly SemaphoreSlim _importGate = new(1, 1);

    // Snapshot states of the builds this debugger took in (written inside _importGate). Builds that failed to be taken in are not included (retried at the next registration).
    private readonly Dictionary<Guid, BuildSnapshotState> _imported = [];

    private string? BuildsDirectory => RtdRootState.Resolve(options).DirectoryPath is { } rtdRoot
        ? Path.Combine(SessionFileLayout.BuildSessionDirectory(rtdRoot), SessionFileLayout.BuildsDirectoryName)
        : null;

    /// <summary>
    /// Takes the source (zip) that arrived at registration into builds/, and returns the snapshot state. For a BuildId already taken in, returns the previous state without taking it in.
    /// A failure is left in the log and does not stop the registration; it is returned as a state (<see cref="BuildSnapshotSource.NotAvailable"/>).
    /// </summary>
    /// <param name="instrumentationMap">Already validated Map. Only names in its FileMappings are accepted as zip entries.</param>
    public async Task<BuildSnapshotState> ImportAsync(ProjectInstrumentationMap instrumentationMap, DeliveredSourceSnapshot delivered, CancellationToken cancellationToken = default)
    {
        var buildsDirectory = BuildsDirectory;
        if (buildsDirectory == null)
        {
            return BuildSnapshotState.NotAvailable(BuildSnapshotMissingReason.NoOutput, MapFiles(instrumentationMap));
        }

        await _importGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_imported.TryGetValue(instrumentationMap.BuildId, out var imported))
            {
                // One copy for multiple runs of the same build.
                return imported;
            }

            var targetDirectory = Path.Combine(buildsDirectory, SessionFileLayout.BuildBuildDirectoryName(instrumentationMap.BuildId));
            var targetSourceDirectory = Path.Combine(targetDirectory, InstrumentationMapFile.SourceSnapshotDirectoryName);
            BuildSnapshotMissingReason? missingReason = null;
            if (delivered.Archive is { } archive)
            {
                var extract = await fileStore.ExtractArchiveAsync(archive, EntryPaths(instrumentationMap), targetSourceDirectory, cancellationToken).ConfigureAwait(false);
                if (!extract.IsCopied)
                {
                    // An entry outside the Map, a limit exceeded, or a broken zip. Do not place the source; write the reason to the state.
                    missingReason = BuildSnapshotMissingReason.Rejected;
                    _log.LogWarning("Source snapshot was not imported; storing the map and the reason: {Reason}", extract.RejectionReason);
                }
            }
            else
            {
                // A registration without source. Keep at least the Map (the self-containment of a Recording needs the Map too).
                _log.LogWarning("The registration carries no source snapshot; storing the map and the reason: {Reason}", delivered.AbsentReason);
                missingReason = delivered.AbsentReason;
            }

            var state = missingReason is { } reason
                ? new BuildSnapshotState(BuildSnapshotSource.Missing, reason, MapFiles(instrumentationMap))
                : StateOfCopiedSource(instrumentationMap, targetSourceDirectory);

            await fileStore.WriteFileAtomicAsync(
                Path.Combine(targetDirectory, BuildSnapshotFormatter.FileName),
                BuildSnapshotFormatter.Format(instrumentationMap.BuildId, state),
                cancellationToken).ConfigureAwait(false);
            await fileStore.WriteFileAtomicAsync(
                Path.Combine(targetDirectory, InstrumentationMapFile.Name),
                ProjectInstrumentationMapSerializer.Serialize(instrumentationMap),
                cancellationToken).ConfigureAwait(false);

            _imported[instrumentationMap.BuildId] = state;
            _log.LogInformation("Build snapshot imported: BuildId={BuildId}, Source={Source}", instrumentationMap.BuildId, state.Source);
            return state;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never stop the registration because of an import failure. The Map marker is still absent, so it is retried at the next registration of the same build. Shown as a state on the screen and in the Control API.
            _log.LogWarning(ex, "Failed to import build snapshot: BuildId={BuildId}", instrumentationMap.BuildId);
            return BuildSnapshotState.NotAvailable(BuildSnapshotMissingReason.ImportFailed, MapFiles(instrumentationMap));
        }
        finally
        {
            _importGate.Release();
        }
    }

    /// <summary>Whether the copied source has all the files of the Map. Lists the missing files by their relative paths in the Map.</summary>
    /// <remarks>The legitimate rewriter puts in all files of the Map, so a zip with none of them is treated as not accepted.</remarks>
    private BuildSnapshotState StateOfCopiedSource(ProjectInstrumentationMap instrumentationMap, string targetSourceDirectory)
    {
        var missing = instrumentationMap.FileMappings
            .Select(fileMapping => fileMapping.FileRelativePath)
            .Where(relativePath => !ContainedPath.TryCombine(targetSourceDirectory, relativePath, out var copiedPath) || !fileStore.FileExists(copiedPath))
            .ToArray();
        if (missing.Length == 0)
        {
            return BuildSnapshotState.Complete;
        }

        return new BuildSnapshotState(
            missing.Length == instrumentationMap.FileMappings.Count ? BuildSnapshotSource.Missing : BuildSnapshotSource.Partial,
            missing.Length == instrumentationMap.FileMappings.Count ? BuildSnapshotMissingReason.Rejected : null,
            missing);
    }

    private static string[] MapFiles(ProjectInstrumentationMap instrumentationMap)
        => [.. instrumentationMap.FileMappings.Select(fileMapping => fileMapping.FileRelativePath)];

    /// <summary>Zip entry name → relative path under the folder. Names outside the Map are never accepted.</summary>
    private static Dictionary<string, string> EntryPaths(ProjectInstrumentationMap instrumentationMap)
    {
        var entryPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var fileMapping in instrumentationMap.FileMappings)
        {
            entryPaths.TryAdd(SourceSnapshotArchive.EntryName(fileMapping.FileRelativePath), fileMapping.FileRelativePath);
        }

        return entryPaths;
    }

    /// <summary>Returns the folder of a build already taken in (null if it is not taken in or output is disabled).</summary>
    public string? TryGetBuildDirectory(Guid buildId)
    {
        var buildsDirectory = BuildsDirectory;
        if (buildsDirectory == null)
        {
            return null;
        }

        var targetDirectory = Path.Combine(buildsDirectory, SessionFileLayout.BuildBuildDirectoryName(buildId));
        return fileStore.FileExists(Path.Combine(targetDirectory, InstrumentationMapFile.Name)) ? targetDirectory : null;
    }

    /// <summary>Snapshot state of a build already taken in (the same as the content of the snapshot state file). null for a build not taken in or that failed to be taken in.</summary>
    public BuildSnapshotState? TryGetState(Guid buildId)
    {
        _importGate.Wait();
        try
        {
            return _imported.GetValueOrDefault(buildId);
        }
        finally
        {
            _importGate.Release();
        }
    }

    /// <summary>Copies a build already taken in to a Recording or the like. false if it is not taken in (the caller warns).</summary>
    public async Task<bool> TryCopyBuildToAsync(Guid buildId, string targetDirectory, CancellationToken cancellationToken)
    {
        var sourceDirectory = TryGetBuildDirectory(buildId);
        if (sourceDirectory == null)
        {
            return false;
        }

        await fileStore.CopyDirectoryAsync(sourceDirectory, targetDirectory, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Matches the source on the current disk with the hashes in the Map, and returns the drift as facts (a file without a hash "cannot be verified").</summary>
    /// <param name="diskRoot">Project folder on the current disk that may be read. If there is none (a Map of another OS or UNC), all files are "unreadable" without reading.</param>
    public SourceDriftReport DetectDrift(ProjectInstrumentationMap instrumentationMap, string? diskRoot)
    {
        var drifts = new List<SourceFileDrift>();
        foreach (var fileMapping in instrumentationMap.FileMappings)
        {
            if (fileMapping.ContentSha256.Length == 0)
            {
                // There is no build-time hash. It cannot be verified, so report it as "unknown" instead of saying "no drift".
                drifts.Add(new SourceFileDrift(fileMapping.FileRelativePath, SourceDriftKind.Unverifiable));
                continue;
            }

            // The relative path is a value of the Map. Never read it unless it stays under the project folder (cannot be verified = unreadable).
            // Missing and unreadable both cannot be verified, so report both as "unreadable" (the contract of SourceDriftKind).
            var diskRead = diskRoot is not null && ContainedPath.TryCombine(diskRoot, fileMapping.FileRelativePath, out var diskPath)
                ? fileStore.ReadFileBytes(diskPath)
                : ReadResult<byte[]>.Unreadable("The file is not under a project folder this debugger reads.");
            if (!diskRead.TryGetValue(out var diskBytes))
            {
                drifts.Add(new SourceFileDrift(fileMapping.FileRelativePath, SourceDriftKind.Unreadable));
                continue;
            }

            if (!string.Equals(SourceContentHash.Compute(diskBytes), fileMapping.ContentSha256, StringComparison.Ordinal))
            {
                drifts.Add(new SourceFileDrift(fileMapping.FileRelativePath, SourceDriftKind.Modified));
            }
        }

        return new SourceDriftReport(instrumentationMap.BuildId, timeProvider.GetUtcNow(), drifts);
    }
}
