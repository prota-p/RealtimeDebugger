using RealtimeDebugger.Governance;
using RealtimeDebugger.Observation.Domain.Models.Processes;

namespace RealtimeDebugger.Observation.Domain.Models.Usage;

/// <summary>Window of the `Observation Usage` of a run. Holds the per-tick values of the most recent <see cref="WindowTicks"/> periods, and adds them up when read.</summary>
/// <remarks>
/// The only writer is the single tick processing, which replaces an immutable list. A reader grabs the list once and adds up on its own thread (there is no lock; tick processing does no adding).
/// The window is cut by tick number. A period that did not arrive is not in the list, so it amounts to being counted as 0.
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class RunUsageWindow
{
    /// <summary>Number of periods to look at (3 seconds with a 100 ms period).</summary>
    public const int WindowTicks = 30;

    /// <summary>Number of statements returned as those with large amounts.</summary>
    public const int HeaviestStatementCount = 10;

    private TickUsage[] _ticks = [];

    /// <summary>Adds one tick's worth, and discards the ticks that have left the window. Called only from the tick processing thread.</summary>
    public void Add(TickUsage tick)
    {
        var current = _ticks;
        var keepFrom = 0;
        while (keepFrom < current.Length && current[keepFrom].TickSeq + WindowTicks <= tick.TickSeq)
        {
            keepFrom++;
        }

        var next = new TickUsage[current.Length - keepFrom + 1];
        Array.Copy(current, keepFrom, next, 0, current.Length - keepFrom);
        next[^1] = tick;
        Volatile.Write(ref _ticks, next);
    }

    /// <summary>Creates the present value. null if not even one tick has arrived yet. Can be called from any thread.</summary>
    public ObservationUsageSummary? Summarize(IReadOnlyDictionary<Guid, ObservedProject> projects)
    {
        var ticks = Volatile.Read(ref _ticks);
        if (ticks.Length == 0)
        {
            return null;
        }

        var latest = ticks[^1];
        long traceEvents = 0;
        long? tickBytes = null;
        long longestCycleNanos = 0;
        var threads = new Dictionary<int, long>();
        var statements = new Dictionary<(Guid BuildId, int StatementId), StatementTotal>();
        foreach (var tick in ticks)
        {
            traceEvents = Math.Max(traceEvents, tick.TraceEventCount);
            if (tick.TickBytes is { } bytes)
            {
                tickBytes = Math.Max(tickBytes ?? 0, bytes);
            }

            longestCycleNanos = Math.Max(longestCycleNanos, tick.LongestCycleNanos);
            foreach (var thread in tick.Threads)
            {
                threads[thread.ThreadId] = threads.GetValueOrDefault(thread.ThreadId) + thread.CaptureNanos;
            }

            foreach (var statement in tick.Statements)
            {
                var key = (statement.BuildId, statement.StatementId);
                if (!statements.TryGetValue(key, out var total))
                {
                    statements[key] = total = new StatementTotal();
                }

                total.Add(statement);
            }
        }

        var windowNanos = WindowTicks * latest.CycleIntervalNanos;
        return new ObservationUsageSummary(
            windowNanos / 1e9,
            new UsageAmount(traceEvents, latest.TraceEventLimit),
            tickBytes is { } used ? new UsageAmount(used, latest.TickByteLimit) : null,
            new CycleUsage(ToMicros(longestCycleNanos), ToMicros(latest.CycleIntervalNanos)),
            BusiestThreadOf(threads, windowNanos),
            SeekBackOf(projects, latest),
            HeaviestStatementsOf(statements, projects));
    }

    // For equal times, the thread with the smaller number (so that it does not alternate on every read)
    private static ThreadCaptureUsage? BusiestThreadOf(Dictionary<int, long> threads, long windowNanos)
    {
        (int ThreadId, long Nanos)? busiest = null;
        foreach (var (threadId, nanos) in threads)
        {
            if (busiest is not { } current || nanos > current.Nanos || (nanos == current.Nanos && threadId < current.ThreadId))
            {
                busiest = (threadId, nanos);
            }
        }

        return busiest is { } found ? new ThreadCaptureUsage(found.ThreadId, ToMicros(found.Nanos), ToMicros(windowNanos)) : null;
    }

    private static List<SeekBackUsage> SeekBackOf(IReadOnlyDictionary<Guid, ObservedProject> projects, TickUsage latest)
    {
        var seekBack = new List<SeekBackUsage>(projects.Count);
        foreach (var project in projects.Values.OrderBy(project => project.ProjectStableKey, StringComparer.Ordinal).ThenBy(project => project.BuildId))
        {
            var (from, shortenedByTraceLimit, isFull, capacity, traceBytes, traceMemoryLimitBytes) = project.FlightRecorder.CaptureSeekBackRange();
            var seconds = from is { } at ? Math.Max((latest.At - at).TotalSeconds, 0) : 0;
            SeekBackShortenedBy? shortenedBy = shortenedByTraceLimit ? SeekBackShortenedBy.Memory : isFull ? null : SeekBackShortenedBy.NotYetFull;
            seekBack.Add(new SeekBackUsage(
                NullIfEmpty(project.ProjectStableKey), project.BuildId, seconds, capacity * (latest.CycleIntervalNanos / 1e9), shortenedBy,
                new UsageAmount(traceBytes, traceMemoryLimitBytes),
                project.SessionFiles is { } files
                    ? new SessionFileSeekBack(Math.Max((latest.At - files.From).TotalSeconds, 0), files.WindowTicks * (latest.CycleIntervalNanos / 1e9), files.ShortenedBy)
                    : null));
        }

        return seekBack;
    }

    private static List<StatementUsage> HeaviestStatementsOf(
        Dictionary<(Guid BuildId, int StatementId), StatementTotal> statements,
        IReadOnlyDictionary<Guid, ObservedProject> projects)
        => [.. statements
            .OrderByDescending(pair => pair.Value.Bytes)
            .ThenByDescending(pair => pair.Value.CaptureNanos)
            .ThenBy(pair => pair.Key.BuildId)
            .ThenBy(pair => pair.Key.StatementId)
            .Take(HeaviestStatementCount)
            .Select(pair => new StatementUsage(
                projects.TryGetValue(pair.Key.BuildId, out var project) ? NullIfEmpty(project.ProjectStableKey) : null,
                pair.Key.BuildId,
                pair.Key.StatementId,
                pair.Value.Hits,
                ToMicros(pair.Value.CaptureNanos),
                ToMicros(pair.Value.LongestCaptureNanos),
                pair.Value.Bytes,
                pair.Value.LocalsBytes,
                [.. pair.Value.WatchExpressions
                    .OrderByDescending(watchExpression => watchExpression.Value)
                    .ThenBy(watchExpression => watchExpression.Key, StringComparer.Ordinal)
                    .Select(watchExpression => new WatchExpressionUsage(watchExpression.Key, watchExpression.Value))]))];

    private static long ToMicros(long nanos) => nanos / 1000;

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private sealed class StatementTotal
    {
        public int Hits { get; private set; }

        public long CaptureNanos { get; private set; }

        public long LongestCaptureNanos { get; private set; }

        public long Bytes { get; private set; }

        public long LocalsBytes { get; private set; }

        public Dictionary<string, long> WatchExpressions { get; } = new(StringComparer.Ordinal);

        public void Add(TickStatementUsage statement)
        {
            Hits += statement.Hits;
            CaptureNanos += statement.CaptureNanos;
            LongestCaptureNanos = Math.Max(LongestCaptureNanos, statement.LongestCaptureNanos);
            LocalsBytes += statement.LocalsBytes;
            Bytes += statement.EventBytes + statement.LocalsBytes;
            foreach (var watchExpression in statement.WatchExpressions)
            {
                WatchExpressions[watchExpression.Expression] = WatchExpressions.GetValueOrDefault(watchExpression.Expression) + watchExpression.Bytes;
                Bytes += watchExpression.Bytes;
            }
        }
    }
}
