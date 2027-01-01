using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Usage;

/// <summary>`Observation Usage` of one tick (the amounts counted by the debuggee, and the per-statement amounts counted by the debugger). Immutable.</summary>
/// <remarks>An element of the run's window (<see cref="RunUsageWindow"/>). The reader does the adding (tick processing only creates and places one tick's worth).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed record TickUsage(
    ulong TickSeq,
    DateTimeOffset At,
    int TraceEventCount,
    int TraceEventLimit,
    int? TickBytes,
    int TickByteLimit,
    long LongestCycleNanos,
    long CycleIntervalNanos,
    IReadOnlyList<TickThreadUsage> Threads,
    IReadOnlyList<TickStatementUsage> Statements);

/// <summary>Time one thread spent capturing values in the tick.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly record struct TickThreadUsage(int ThreadId, long CaptureNanos);

/// <summary>Time and amount the hits of one statement used in the tick.</summary>
/// <param name="Hits">Number of recorded hits (hits removed by the limit of one message are not included; they are included in the time).</param>
/// <param name="EventBytes">Amount of the hit containers themselves (excluding values).</param>
/// <param name="WatchExpressions">Amount per expression (those with the same expression are added together).</param>
[DomainRole(DomainRole.ValueObject)]
internal readonly record struct TickStatementUsage(
    Guid BuildId,
    int StatementId,
    int Hits,
    long CaptureNanos,
    long LongestCaptureNanos,
    long EventBytes,
    long LocalsBytes,
    IReadOnlyList<TickWatchExpressionUsage> WatchExpressions);

/// <summary>Amount used by the values of one expression in the tick.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly record struct TickWatchExpressionUsage(string Expression, long Bytes);
