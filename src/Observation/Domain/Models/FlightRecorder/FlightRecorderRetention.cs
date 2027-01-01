using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.FlightRecorder;

/// <summary>Retention policy of the Flight Recorder rings. RingTicks is primary (the tick window common to both layers), MemoryLimitBytes is the safeguard for Layer 1, TraceMemoryLimitBytes is the limit for Layer 2, and CheckpointIntervalTicks is the interval of checkpoints for seeking (0 = none placed).</summary>
/// <remarks>The authority for the default values is <see cref="Public.DebuggerHostOptions"/> (Public). Domain only computes the effective capacity from the given values and holds no defaults. The UI asks DebuggerHost for the same values (the numbers are not duplicated).</remarks>
[DomainRole(DomainRole.ValueObject)]
public readonly record struct FlightRecorderRetention(int RingTicks, long MemoryLimitBytes, long TraceMemoryLimitBytes, int CheckpointIntervalTicks);
