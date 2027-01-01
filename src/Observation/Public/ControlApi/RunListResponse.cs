using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Usage;

namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Response of `GET /api/runs`. The minimal list for resolving the target of a Command (run id + project).</summary>
/// <remarks>
/// It holds only registered runs, so there is no "alive" field (always alive).
/// Execution facts themselves (ticks, hits) are not returned here; name the chosen run and project in the live read API.
/// </remarks>
/// <param name="Runs">Connected runs. Runs that have ended do not appear here (read `session/` or `recordings/`).</param>
[Governance.ExternalShape]
public sealed record RunListResponse(IReadOnlyList<RunSummary> Runs);

/// <summary>Outline metadata of one run, and the list of projects the run has. Missing metadata (label, entry assembly) is expressed as null.</summary>
/// <param name="RunId">Identifier of the run (one startup of the debuggee). The same across reconnections. Used to name the target of live reads and Inspect.</param>
/// <param name="ProcessId">Process id of the debuggee. null for a run whose pid cannot be read (WebAssembly).</param>
/// <param name="ProcessName">Process name. The entry assembly name for a run whose pid cannot be read.</param>
/// <param name="StartedAt">When the debuggee's RTD runtime started (not the start time of the process).</param>
/// <param name="MachineName">Name of the machine the debuggee runs on.</param>
/// <param name="UserLabel">Label the user gave to the run. null if none.</param>
/// <param name="EntryAssemblyName">Entry assembly name. null if unknown.</param>
/// <param name="Projects">Projects (builds) this run registered.</param>
/// <param name="Unrecorded">Marks of observations that could not be put in the records of this run (same as `unrecorded` of run-info). Always returned, even if empty.</param>
/// <param name="Usage">`Observation Usage` of this run (current value). null if usage has not arrived yet.</param>
[Governance.ExternalShape]
public sealed record RunSummary(
    Guid RunId,
    int? ProcessId,
    string ProcessName,
    DateTimeOffset StartedAt,
    string MachineName,
    string? UserLabel,
    string? EntryAssemblyName,
    IReadOnlyList<ProjectSummary> Projects,
    IReadOnlyList<UnrecordedObservationSummary> Unrecorded,
    ObservationUsageSummary? Usage = null);

/// <summary>One mark of an observation that could not be put in the records of a run (its scope is the whole run). Reason has the same vocabulary as run-info.</summary>
/// <param name="Reason">Why it could not be put in. If there is any other than <see cref="UnrecordedObservationReason.NotWrittenToSession"/>, the records of the run are not complete.</param>
/// <param name="BuildId">Build the mark belongs to. null if unknown.</param>
/// <param name="ProjectName">Registered name of the project the mark belongs to. null if unknown.</param>
/// <param name="FirstTickSeq">Tick that first got this mark. null if unknown.</param>
[Governance.ExternalShape]
public sealed record UnrecordedObservationSummary(
    UnrecordedObservationReason Reason,
    Guid? BuildId,
    string? ProjectName,
    ulong? FirstTickSeq);

/// <summary>One project of a run. The identity of observation facts is <paramref name="BuildId"/>, and `{project}` of a read port takes a BuildId or a Key.</summary>
/// <param name="Name">Registered name (same as the Explorer on the screen).</param>
/// <param name="ProjectStableKey">Name used to refer to it (in configuration). null for a project without a key (outside `.rtd/`), which read ports name by BuildId.</param>
/// <param name="BuildId">Identifier of the build. Changes with every build, and a statementId is looked up in the Instrumentation Map of this build.</param>
/// <param name="BuildSnapshot">State of the Build Snapshot copy (whether the source of that time is complete, and if not, which file is missing and why).</param>
/// <param name="SourceDrift">Files whose source on the current disk differs from the build-time hash or cannot be compared. Empty means "no drift"; null means not compared (not "no drift").</param>
[Governance.ExternalShape]
public sealed record ProjectSummary(
    string Name,
    string? ProjectStableKey,
    Guid BuildId,
    BuildSnapshotState? BuildSnapshot,
    IReadOnlyList<SourceFileDrift>? SourceDrift);
