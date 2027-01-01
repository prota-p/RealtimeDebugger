using System;
using System.Collections.Concurrent;
using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;

namespace RealtimeDebugger.Observation.Domain.Models.Processes;

/// <summary>Per-process context managed by the debugger. There are several, one per process, looked up through ProcessRepository.</summary>
/// <remarks>
/// The process is the aggregate root, and projects hang under it.
/// A boundary so that BuildIds are not managed on their own across runs, and for keeping the run → project hierarchy in the API as well.
/// </remarks>
[DomainRole(DomainRole.AggregateRoot)]
public class ObservedProcess
{
    private readonly ConcurrentDictionary<Guid, ObservedProject> _projects = new();

    // Protects: the replacement of _unrecorded (added to from two threads, tick processing and registration; readers receive an immutable array).
    private readonly Lock _unrecordedGate = new();
    private UnrecordedObservation[] _unrecorded = [];

    /// <summary>Process id of the OS. Part of the Run Summary; <see cref="RunId"/> is used for identification (pids are reused). null on platforms where it cannot be read (WebAssembly).</summary>
    public int? ProcessId { get; private set; }

    /// <summary>The process id the run declared, only if the debugger itself confirmed that the process holding the current connection is that process. null if not confirmed.</summary>
    /// <remarks>
    /// <see cref="ProcessId"/> is what the debuggee says (for display and records), and may be an id of another machine or a false one.
    /// Whatever chooses something on this PC by a process id (the window a `Screenshot` captures) uses only this.
    /// </remarks>
    internal int? ConfirmedProcessId
    {
        get
        {
            var id = Volatile.Read(ref _confirmedProcessId);
            return id > 0 ? id : null;
        }
    }

    // 0 = not confirmed (a process id is never 0 or negative here). Written at registration and reconnection, read by the capture worker thread.
    private int _confirmedProcessId;

    public string ProcessName { get; private set; } = string.Empty;

    /// <summary>Start time of the run (when the RTD runtime of the debuggee started). Used for the run folder name and the sort order.</summary>
    public DateTimeOffset RunStartedAt { get; private set; }

    public string CommandLineArgs { get; private set; } = string.Empty;

    public string MachineName { get; private set; } = string.Empty;

    /// <summary>Identifier of the Run (one launch of the debuggee process). The same value for the same execution, even across a reconnection after a brief disconnection or a debugger restart (connection ≠ execution).</summary>
    public Guid RunId { get; private set; }

    /// <summary>Label given by the user (Run Summary; empty if not given).</summary>
    public string UserLabel { get; private set; } = string.Empty;

    /// <summary>Name of the entry assembly (Run Summary; empty in environments where it cannot be obtained).</summary>
    public string EntryAssemblyName { get; private set; } = string.Empty;

    // The WebSocket client id is an internal matter of the transport, so it is not exposed on the public API surface (used only inside the library and by tests)
    internal Guid WebSocketClientId { get; private set; }

    /// <summary>Number of the last received tick (used to discard a tick received a second time and to find ticks that did not arrive). null if none has been received yet.</summary>
    /// <remarks>The only writer is the single tick processing loop.</remarks>
    public ulong? LastReceivedTickSeq { get; private set; }

    /// <summary>The last tick the debuggee stated in the end signal. null if no signal has been received; if the signal has no number, only <see cref="HasEndNotice"/> is true.</summary>
    public ulong? EndNoticeTickSeq { get; private set; }

    /// <summary>Whether the end signal was received on this connection.</summary>
    public bool HasEndNotice { get; private set; }

    /// <summary>Run End. null while running.</summary>
    public RunEnd? End => Volatile.Read(ref _end);

    private RunEnd? _end;

    public IReadOnlyDictionary<Guid, ObservedProject> Projects => _projects;

    /// <summary>Table of the Execution Nodes of this run. Node numbers are one sequence per run, and the parent may be a node of another project, so the run holds it, not the project.</summary>
    public ExecutionNodeTable ExecutionNodes { get; } = new();

    private readonly RunUsageWindow _usage = new();

    /// <summary>Adds the usage of this tick to the window. Called only from the tick processing thread.</summary>
    internal void RecordUsage(TickUsage tick) => _usage.Add(tick);

    /// <summary>`Observation Usage` of this run (the present value). null for a run whose usage has not arrived yet and for a run that has ended (the last value is not left as the present value). Can be called from any thread.</summary>
    public ObservationUsageSummary? CaptureUsage() => End == null ? _usage.Summarize(_projects) : null;

    internal ObservedProcess(
        int? processId,
        string processName,
        DateTimeOffset startTime,
        string commandLineArgs,
        string machineName,
        Guid runId,
        string userLabel,
        string entryAssemblyName,
        Guid webSocketClientId,
        int? confirmedProcessId = null)
    {
        _confirmedProcessId = confirmedProcessId ?? 0;
        ProcessId = processId;
        ProcessName = processName ?? string.Empty;
        RunStartedAt = startTime;
        CommandLineArgs = commandLineArgs ?? string.Empty;
        MachineName = machineName ?? string.Empty;
        RunId = runId;
        UserLabel = userLabel ?? string.Empty;
        EntryAssemblyName = entryAssemblyName ?? string.Empty;
        WebSocketClientId = webSocketClientId;
    }

    /// <summary>Adds a project under this process. Re-registration of the same BuildId replaces it.</summary>
    internal void AddProject(ObservedProject project)
    {
        if (project == null)
            throw new ArgumentNullException(nameof(project));

        _projects[project.BuildId] = project;
    }

    /// <summary>Advances the number of the received tick.</summary>
    internal void RecordReceivedTick(ulong tickSeq) => LastReceivedTickSeq = tickSeq;

    /// <summary>The end signal was received.</summary>
    internal void RecordEndNotice(ulong? lastTickSeq)
    {
        HasEndNotice = true;
        EndNoticeTickSeq = lastTickSeq;
    }

    /// <summary>The connection was cut. Decides how the run ended by whether there was a signal.</summary>
    internal RunEnd MarkEnded()
    {
        var end = new RunEnd(HasEndNotice ? RunEndKind.Completed : RunEndKind.Disconnected, LastReceivedTickSeq);
        Volatile.Write(ref _end, end);
        return end;
    }

    /// <summary>The same run identified itself again on a new connection. The record (projects and the windows of both layers) is used as is, and only the connection (with what was confirmed about it) and the end are replaced.</summary>
    internal void Rebind(Guid webSocketClientId, int? confirmedProcessId)
    {
        WebSocketClientId = webSocketClientId;
        Volatile.Write(ref _confirmedProcessId, confirmedProcessId ?? 0);
        HasEndNotice = false;
        EndNoticeTickSeq = null;
        Volatile.Write(ref _end, null);
    }

    public ObservedProject? GetProject(Guid buildId) => _projects.TryGetValue(buildId, out var project) ? project : null;

    /// <summary>Marks of observations that could not be put in the record of this run (their scope is the whole run). In the order added.</summary>
    public IReadOnlyList<UnrecordedObservation> Unrecorded => Volatile.Read(ref _unrecorded);

    /// <summary>Adds a mark. If a mark with the same reason × BuildId already exists, does not add and returns false (keeps the first seen tick).</summary>
    [Governance.MarkSink]
    internal bool TryAddUnrecorded(UnrecordedObservation unrecorded)
    {
        lock (_unrecordedGate)
        {
            foreach (var existing in _unrecorded)
            {
                if (existing.Reason == unrecorded.Reason && existing.BuildId == unrecorded.BuildId)
                {
                    return false;
                }
            }

            Volatile.Write(ref _unrecorded, [.. _unrecorded, unrecorded]);
            return true;
        }
    }

    /// <summary>
    /// Returns the projects that match a designation from outside (a BuildId or a ProjectStableKey). The identity of observed facts is the BuildId, and the Key is a name for finding it.
    /// If it is a GUID that matches the BuildId of a build of this run, looks it up as a BuildId; otherwise as a Key.
    /// </summary>
    /// <remarks>
    /// Several builds in the same run can match a Key (a plugin was reloaded within one launch). Returns all of them without choosing, and the reader does not answer unless there is exactly one.
    /// A project without a key is not matched by Key (look it up by BuildId).
    /// </remarks>
    public IReadOnlyList<ObservedProject> FindProjects(string projectSpecifier)
    {
        if (Guid.TryParse(projectSpecifier, out var buildId) && GetProject(buildId) is { } byBuild)
        {
            return [byBuild];
        }

        if (projectSpecifier.Length == 0)
        {
            return [];
        }

        return [.. _projects.Values
            .Where(project => project.ProjectStableKey == projectSpecifier)
            .OrderBy(project => project.BuildId)];
    }
}
