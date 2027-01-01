using System;
using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Observation.Public.Processes;

/// <summary>Payload of the process disconnection notification.</summary>
public class ProcessTerminatedEventArgs : EventArgs
{
    /// <summary>The pid. null on platforms where it cannot be read (WebAssembly).</summary>
    public int? ProcessId { get; init; }

    public string ProcessName { get; init; } = string.Empty;

    /// <summary>Identifier of the run that ended. Both connection and disconnection state the run, so subscribers identify the run by this, not by pid.</summary>
    /// <remarks>
    /// A pid is unique only within a machine and is reused after the process ends. In multi-machine observation, a live run on another machine
    /// would be treated as ended along with it, so the pid must not be used to identify a run.
    /// </remarks>
    public Guid RunId { get; init; }

    /// <summary>How it ended (ended with the signal, or disconnected without the signal), and the last tick received.</summary>
    public RunEnd End { get; init; } = new(RunEndKind.Disconnected, null);

    /// <summary>Marks of the run at the time it ended. Marks added after the last tick (ticks found not to have arrived by the end signal) do not appear in tick updates, so they are passed here.</summary>
    public IReadOnlyList<UnrecordedObservation> Unrecorded { get; init; } = [];
}
