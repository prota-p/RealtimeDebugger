using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Usage;

/// <summary>`Observation Usage` of a run (the present value). For each quantity, states the used value and the limit as a pair (the reader divides to get the ratio).</summary>
/// <remarks>
/// Looks at the most recent <paramref name="WindowSeconds"/> seconds (30 periods). Not a sequence of facts (it has no history; Observation Loss states what was discarded over a limit).
/// The time and amount of hits discarded by overflow are not included (the debuggee discards them before capturing values).
/// </remarks>
/// <param name="WindowSeconds">Length being looked at (seconds).</param>
/// <param name="TraceEvents">Number of trace events in one period. <c>used</c> is the number the debuggee tried to queue in the period with the most (it includes discarded ones, so it can exceed the limit).</param>
/// <param name="TickBytes">Size of one tick message (bytes). <c>used</c> is the size of the largest tick before trace events were removed. null if no tick has trace events.</param>
/// <param name="Cycle">Time of one period in which the debuggee assembles and sends a tick.</param>
/// <param name="BusiestThread">The application thread that spent the most time capturing values. null if there are no hits.</param>
/// <param name="SeekBack">How far back the screen and the Control API can go, per project.</param>
/// <param name="HeaviestStatements">Statements with large amounts (largest first; the top 10).</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record ObservationUsageSummary(
    double WindowSeconds,
    UsageAmount TraceEvents,
    UsageAmount? TickBytes,
    CycleUsage Cycle,
    ThreadCaptureUsage? BusiestThread,
    IReadOnlyList<SeekBackUsage> SeekBack,
    IReadOnlyList<StatementUsage> HeaviestStatements);

/// <summary>Pair of a used value and a limit.</summary>
/// <param name="Used">The used value.</param>
/// <param name="Limit">The limit.</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record UsageAmount(long Used, long Limit);

/// <summary>Time of a period. Over the limit, the interval between ticks gets longer (this is not a loss).</summary>
/// <param name="UsedMicros">The longest period (microseconds).</param>
/// <param name="LimitMicros">Length of the period (microseconds).</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record CycleUsage(long UsedMicros, long LimitMicros);

/// <summary>Time an application thread spent capturing values.</summary>
/// <param name="ThreadId">The thread (managed thread id).</param>
/// <param name="CaptureMicros">Total time spent capturing values during the length being looked at (microseconds).</param>
/// <param name="WallMicros">Real time of the length being looked at (microseconds).</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record ThreadCaptureUsage(int ThreadId, long CaptureMicros, long WallMicros);

/// <summary>How far back the screen and the Control API can go (per project).</summary>
/// <param name="Project">Name for the project. null for a project without a key.</param>
/// <param name="BuildId">Identifier of the build.</param>
/// <param name="Seconds">Seconds from the oldest tick one can go back to with values to the latest tick.</param>
/// <param name="WindowSeconds">Length of the window (seconds it can hold when periods with execution continue). Periods without execution do not use the window, so <paramref name="Seconds"/> becomes longer than this.</param>
/// <param name="ShortenedBy">Reason it is shorter than the window. null if it is not shorter.</param>
/// <param name="TraceMemory">Estimated memory used by the value record, and its limit (bytes). At the limit, the oldest is discarded and <paramref name="Seconds"/> shrinks. Before that, it indicates how far it can grow (current seconds × limit ÷ used).</param>
/// <param name="SessionFiles">How far back the session's trace-log files go. null if the trace-log of this project has not been written yet.</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record SeekBackUsage(
    string? Project,
    Guid BuildId,
    double Seconds,
    double WindowSeconds,
    SeekBackShortenedBy? ShortenedBy,
    UsageAmount TraceMemory,
    SessionFileSeekBack? SessionFiles = null);

/// <summary>How far back the session's trace-log files go (per project).</summary>
/// <param name="Seconds">Seconds from when the oldest remaining file was started to the latest tick.</param>
/// <param name="WindowSeconds">Length covered by the number of files kept (seconds it can hold when files are not cut by size).</param>
/// <param name="ShortenedBy">Reason it is shorter than the window. null if it is not shorter.</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record SessionFileSeekBack(double Seconds, double WindowSeconds, SeekBackShortenedBy? ShortenedBy);

/// <summary>Reason the time one can go back is shorter than the window.</summary>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public enum SeekBackShortenedBy
{
    /// <summary>The value record reached the memory limit, and the oldest was discarded.</summary>
    Memory,

    /// <summary>It has not run for the length of the window yet.</summary>
    NotYetFull,

    /// <summary>Files were cut by size, so the number of files kept was reached early, and the oldest were deleted.</summary>
    FileSize,
}

/// <summary>Time and amount one statement (Tracepoint) used during the length being looked at.</summary>
/// <param name="Project">Name for the project. null for a project without a key.</param>
/// <param name="BuildId">Identifier of the build.</param>
/// <param name="StatementId">The statement.</param>
/// <param name="Hits">Number of recorded hits.</param>
/// <param name="CaptureMicros">Total time spent capturing values (microseconds).</param>
/// <param name="LongestCaptureMicros">The longest single capture (microseconds).</param>
/// <param name="Bytes">Estimated memory used by the record (bytes; the same counting as the Flight Recorder limit).</param>
/// <param name="LocalsBytes">Of that, the values of Locals.</param>
/// <param name="WatchExpressions">Of that, the values per expression (largest first). An expression that is a Locals variable itself counts as just one reference.</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record StatementUsage(
    string? Project,
    Guid BuildId,
    int StatementId,
    int Hits,
    long CaptureMicros,
    long LongestCaptureMicros,
    long Bytes,
    long LocalsBytes,
    IReadOnlyList<WatchExpressionUsage> WatchExpressions);

/// <summary>Amount used by the values of one expression.</summary>
/// <param name="Expression">The expression.</param>
/// <param name="Bytes">Estimated memory (bytes).</param>
[DomainRole(DomainRole.ValueObject)]
[ExternalShape]
public sealed record WatchExpressionUsage(string Expression, long Bytes);
