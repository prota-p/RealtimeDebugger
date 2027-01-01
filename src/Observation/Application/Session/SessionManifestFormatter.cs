using System.Text.Json;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>The single owner of the schema knowledge of `session-info.json` (the index of runs) and `run-info.json` (the Run Summary).</summary>
/// <remarks>
/// The Run Summary of run-info is only copied as a fact, and is never used to judge the identity of a run (configuration-persistence.md「観測事実の run 次元」).
/// Missing metadata (entry assembly, label) is expressed by omitting null. The Recording side duplicates run-info as is.
/// </remarks>
internal static class SessionManifestFormatter
{
    private static readonly JsonSerializerOptions SerializerOptions = AiReadableFileJson.IndentedOptions;

    /// <summary>`session-info.json` (the list of the runs of this session).</summary>
    /// <param name="StartedAt">Real time when the debugger started this session.</param>
    /// <param name="Runs">Summary per run folder (in order of folder name).</param>
    [Governance.ExternalShape]
    private sealed record SessionInfoRecord(DateTimeOffset StartedAt, IReadOnlyList<SessionRunEntry> Runs);

    /// <summary>One run row of session-info. The authority for the detailed metadata is run-info.json directly under the run folder; the index has only a summary sufficient to identify the run.</summary>
    /// <param name="Directory">Name of the run folder (under `runs/`).</param>
    /// <param name="RunId"><see cref="Public.ControlApi.RunSummary.RunId"/>.</param>
    /// <param name="ProcessId"><see cref="Public.ControlApi.RunSummary.ProcessId"/>. The field is absent for a run where it cannot be read.</param>
    /// <param name="ProcessName"><see cref="Public.ControlApi.RunSummary.ProcessName"/>.</param>
    /// <param name="StartedAt"><see cref="Public.ControlApi.RunSummary.StartedAt"/>.</param>
    /// <param name="UserLabel"><see cref="Public.ControlApi.RunSummary.UserLabel"/>. The field is absent if there is none.</param>
    [Governance.ExternalShape]
    private sealed record SessionRunEntry(
        string Directory,
        Guid RunId,
        int? ProcessId,
        string ProcessName,
        DateTimeOffset StartedAt,
        string? UserLabel);

    /// <summary>`run-info.json` (the Run Summary; copied as is to Recordings too).</summary>
    /// <param name="RunId"><see cref="Public.ControlApi.RunSummary.RunId"/>.</param>
    /// <param name="ProcessId"><see cref="Public.ControlApi.RunSummary.ProcessId"/>. The field is absent for a run where it cannot be read.</param>
    /// <param name="ProcessName"><see cref="Public.ControlApi.RunSummary.ProcessName"/>.</param>
    /// <param name="StartedAt"><see cref="Public.ControlApi.RunSummary.StartedAt"/>.</param>
    /// <param name="CommandLineArgs">Command-line arguments of the debuggee.</param>
    /// <param name="MachineName"><see cref="Public.ControlApi.RunSummary.MachineName"/>.</param>
    /// <param name="EntryAssemblyName"><see cref="Public.ControlApi.RunSummary.EntryAssemblyName"/>. The field is absent if there is none.</param>
    /// <param name="UserLabel"><see cref="Public.ControlApi.RunSummary.UserLabel"/>. The field is absent if there is none.</param>
    /// <param name="Projects">Projects the run registered, and the folders of their Execution Facts.</param>
    /// <param name="Unrecorded"><see cref="Public.ControlApi.RunSummary.Unrecorded"/>. Always written, even if empty (so that an absent field is not read as "nothing went unrecorded").</param>
    /// <param name="End">How the run ended. Always written, even while it is running.</param>
    [Governance.ExternalShape]
    private sealed record RunInfoRecord(
        Guid RunId,
        int? ProcessId,
        string ProcessName,
        DateTimeOffset StartedAt,
        string CommandLineArgs,
        string MachineName,
        string? EntryAssemblyName,
        string? UserLabel,
        IReadOnlyList<RunProjectRecord> Projects,
        IReadOnlyList<UnrecordedRecord> Unrecorded,
        RunEndRecord End);

    /// <summary>One project of a run (an index to the folder of its Execution Facts).</summary>
    /// <param name="Name"><see cref="Public.ControlApi.ProjectSummary.Name"/>.</param>
    /// <param name="Project">Key of the project (the name it is called by). The field is absent for a project without a key.</param>
    /// <param name="BuildId"><see cref="Public.ControlApi.ProjectSummary.BuildId"/>. The identity of the Execution Facts is run × BuildId.</param>
    /// <param name="Directory">Path of the folder relative to the run folder. Use this instead of assembling it from the name. The field is absent if the Key points outside and cannot be written.</param>
    [Governance.ExternalShape]
    private sealed record RunProjectRecord(string Name, string? Project, Guid BuildId, string? Directory);

    /// <summary>One mark of an observation that could not be put in the record of the run (the same content as <see cref="Public.ControlApi.UnrecordedObservationSummary"/>).</summary>
    /// <param name="Reason"><see cref="Public.ControlApi.UnrecordedObservationSummary.Reason"/>.</param>
    /// <param name="BuildId"><see cref="Public.ControlApi.UnrecordedObservationSummary.BuildId"/>. The field is absent if unknown.</param>
    /// <param name="Project"><see cref="Public.ControlApi.UnrecordedObservationSummary.ProjectName"/>. The field is absent if unknown.</param>
    /// <param name="FirstTick"><see cref="Public.ControlApi.UnrecordedObservationSummary.FirstTickSeq"/>. The field is absent if unknown.</param>
    [Governance.ExternalShape]
    private sealed record UnrecordedRecord(UnrecordedObservationReason Reason, Guid? BuildId, string? Project, ulong? FirstTick);

    /// <summary>End of a run. Always written, even while it is running (so that an absent field is not read as "ended normally").</summary>
    /// <param name="State">Whether it is running, or how it ended.</param>
    /// <param name="LastTick">Last tick received. For a run disconnected without an end signal, what comes after it is unknown. The field is absent if none was received.</param>
    [Governance.ExternalShape]
    private sealed record RunEndRecord(RunState State, ulong? LastTick);

    public static string FormatSessionInfo(DateTimeOffset sessionStartedAt, IEnumerable<(string Directory, ObservedProcess Process)> runs)
        => JsonSerializer.Serialize(
            new SessionInfoRecord(
                sessionStartedAt,
                [.. runs
                    .Select(run => new SessionRunEntry(
                        run.Directory,
                        run.Process.RunId,
                        run.Process.ProcessId,
                        run.Process.ProcessName,
                        run.Process.RunStartedAt,
                        NullIfEmpty(run.Process.UserLabel)))
                    .OrderBy(entry => entry.Directory, StringComparer.Ordinal)]),
            SerializerOptions) + "\n";

    public static string FormatRunInfo(ObservedProcess process)
        => JsonSerializer.Serialize(
            new RunInfoRecord(
                process.RunId,
                process.ProcessId,
                process.ProcessName,
                process.RunStartedAt,
                process.CommandLineArgs,
                process.MachineName,
                NullIfEmpty(process.EntryAssemblyName),
                NullIfEmpty(process.UserLabel),
                [.. process.Projects.Values
                    .OrderBy(project => project.ProjectStableKey, StringComparer.Ordinal)
                    .ThenBy(project => project.BuildId)
                    .Select(project => new RunProjectRecord(
                        project.ProjectName,
                        NullIfEmpty(project.ProjectStableKey),
                        project.BuildId,
                        SessionFileLayout.TryBuildRunProjectRelativePath(project.ProjectStableKey, project.BuildId, out var directory) ? directory : null))],
                [.. process.Unrecorded.Select(unrecorded => new UnrecordedRecord(
                    unrecorded.Reason,
                    unrecorded.BuildId,
                    unrecorded.ProjectName,
                    unrecorded.FirstTickSeq))],
                FormatEnd(process.End)),
            SerializerOptions) + "\n";

    private static RunEndRecord FormatEnd(RunEnd? end)
        => end is null
            ? new RunEndRecord(RunState.Running, LastTick: null)
            : new RunEndRecord(end.Kind == RunEndKind.Completed ? RunState.Completed : RunState.Disconnected, end.LastReceivedTickSeq);

    /// <summary><c>end.state</c> of run-info.</summary>
    [Governance.ExternalShape]
    private enum RunState
    {
        /// <summary>Still running when it was written.</summary>
        Running,

        /// <summary>Ended with an end signal.</summary>
        Completed,

        /// <summary>Disconnected without an end signal. What comes after <c>end.lastTick</c> is unknown.</summary>
        Disconnected,
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
