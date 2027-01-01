using System;

namespace RealtimeDebugger.Observation.Public.Processes;

/// <summary>Payload of the process connection notification.</summary>
public class ProcessConnectedEventArgs : EventArgs
{
    /// <summary>The pid. null on platforms where it cannot be read (WebAssembly).</summary>
    public int? ProcessId { get; init; }

    public string ProcessName { get; init; } = string.Empty;

    public string MachineName { get; init; } = string.Empty;

    /// <summary>Start time of the run (when the RTD runtime started).</summary>
    public DateTimeOffset RunStartedAt { get; init; }

    /// <summary>Identifier of the run. On a brief disconnect and reconnect, it is notified again with the same value (connection ≠ execution).</summary>
    public Guid RunId { get; init; }
}
