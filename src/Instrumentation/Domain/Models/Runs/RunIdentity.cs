using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.Runs;

/// <summary>Identity and external metadata of a Run (one launch of the debuggee process). Settled only once in the lifetime of the process, and immutable afterwards.</summary>
/// <remarks>
/// RunId is a GUID assigned at startup. Announcing the same value on every registration (connection) keeps the same execution from
/// splitting into different runs on a reconnect after a brief drop or a debugger restart (connection ≠ execution). Metadata may be missing (mapped as null if it cannot be obtained).
/// <see cref="ProcessName"/> and <see cref="RunStartedAt"/> are never null (the debugger uses them for the run folder name and the list display).
/// The pid is absent on platforms where it cannot be read (WebAssembly) (0 is not announced).
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class RunIdentity
{
    public Guid RunId { get; }

    public string? UserLabel { get; }

    public string? EntryAssemblyName { get; }

    /// <summary>pid of the OS. External metadata not used for identification; null on platforms without a process API (WebAssembly).</summary>
    public int? ProcessId { get; }

    /// <summary>Process name in the OS. On platforms without a process API, the entry assembly name is used instead.</summary>
    public string ProcessName { get; }

    /// <summary>Start time of the run = the time the RTD runtime started. Taken the same way on all platforms (the process start time is not announced, because some platforms cannot obtain it).</summary>
    public DateTimeOffset RunStartedAt { get; }

    public RunIdentity(
        Guid runId,
        string? userLabel,
        string? entryAssemblyName,
        int? processId,
        string processName,
        DateTimeOffset runStartedAt)
    {
        RunId = runId;
        UserLabel = userLabel;
        EntryAssemblyName = entryAssemblyName;
        ProcessId = processId;
        ProcessName = processName;
        RunStartedAt = runStartedAt;
    }
}
