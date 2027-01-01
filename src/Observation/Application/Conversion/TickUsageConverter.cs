using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Protocol.Messages;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <summary>Builds the <see cref="TickUsage"/> of one tick from the usage that arrived on the tick and the hits recorded in that tick.</summary>
/// <remarks>
/// Times are what the debuggee measured; amounts are counted here from the hits to record (counted the same way as the memory limit of the Flight Recorder).
/// Usage is a current value, not a fact. Unreadable rows (a broken BuildId, an unregistered project, a statement outside the Map) are skipped without leaving a mark
/// (trace events of the same tick are discarded for the same reason, and those leave the mark).
/// This runs on every tick, so the storage per statement is gathered into one array of value types (does not create as many objects as there are statements).
/// </remarks>
internal static class TickUsageConverter
{
    public static TickUsage Convert(
        ObservedProcess process,
        ulong tickSeq,
        DateTimeOffset timestamp,
        ObservationUsage usage,
        IReadOnlyList<TraceEventEntry> traceEvents)
    {
        return new TickUsage(
            tickSeq,
            timestamp,
            Math.Max(usage.TraceEventCount, 0),
            Math.Max(usage.TraceEventLimit, 0),
            usage.HasTickBytes ? ClampToInt(usage.TickBytes) : null,
            ClampToInt(usage.TickByteLimit),
            Math.Max(usage.LongestCycleNanos, 0),
            Math.Max(usage.CycleIntervalNanos, 0),
            ConvertThreads(usage),
            ConvertStatements(process, usage, traceEvents));
    }

    private static int ClampToInt(uint value) => (int)Math.Min(value, int.MaxValue);

    private static IReadOnlyList<TickThreadUsage> ConvertThreads(ObservationUsage usage)
    {
        if (usage.ThreadCaptureTimes.Count == 0)
        {
            return [];
        }

        var threads = new TickThreadUsage[usage.ThreadCaptureTimes.Count];
        for (var i = 0; i < threads.Length; i++)
        {
            var thread = usage.ThreadCaptureTimes[i];
            threads[i] = new TickThreadUsage(thread.ThreadId, Math.Max(thread.TotalNanos, 0));
        }

        return threads;
    }

    private static IReadOnlyList<TickStatementUsage> ConvertStatements(
        ObservedProcess process,
        ObservationUsage usage,
        IReadOnlyList<TraceEventEntry> traceEvents)
    {
        if (usage.CaptureTimes.Count == 0 && traceEvents.Count == 0)
        {
            return [];
        }

        var statements = new StatementAccumulation();
        foreach (var projectTimes in usage.CaptureTimes)
        {
            if (!projectTimes.HasValidBuildId)
            {
                continue;
            }

            var buildId = projectTimes.BuildIdGuid;
            var project = process.GetProject(buildId);
            if (project == null)
            {
                continue;
            }

            foreach (var statement in projectTimes.Statements)
            {
                if ((uint)statement.StatementId >= (uint)project.InstrumentationMap.StatementMappings.Count)
                {
                    continue;
                }

                ref var total = ref statements.Of(buildId, statement.StatementId);
                total.CaptureNanos += Math.Max(statement.TotalNanos, 0);
                total.LongestCaptureNanos = Math.Max(total.LongestCaptureNanos, statement.LongestNanos);
            }
        }

        // The hits to record (unreadable ones are already excluded)
        for (var i = 0; i < traceEvents.Count; i++)
        {
            if (traceEvents[i] is not TraceHitEntry hit)
            {
                continue;
            }

            ref var total = ref statements.Of(hit.BuildId, hit.StatementId);
            total.Hits++;
            total.EventBytes += TraceTickRecord.TraceEventBytes;
            total.LocalsBytes += TraceTickRecord.EstimateNodes(hit.Locals);
            var watchExpressions = hit.WatchExpressions;
            for (var w = 0; w < watchExpressions.Count; w++)
            {
                total.WatchExpressions ??= new Dictionary<string, long>(StringComparer.Ordinal);
                var expression = watchExpressions[w].Name;
                total.WatchExpressions[expression] = total.WatchExpressions.GetValueOrDefault(expression) + TraceTickRecord.EstimateWatchExpression(hit, watchExpressions[w]);
            }
        }

        return statements.ToArray();
    }

    private struct StatementTotal
    {
        public Guid BuildId;
        public int StatementId;
        public int Hits;
        public long CaptureNanos;
        public long LongestCaptureNanos;
        public long EventBytes;
        public long LocalsBytes;
        public Dictionary<string, long>? WatchExpressions;
    }

    /// <summary>Storage for the totals per statement. One array, and a table of "statement → position in the array" per project.</summary>
    private sealed class StatementAccumulation
    {
        private StatementTotal[] _totals = new StatementTotal[16];
        private int _count;

        // The same project is almost always looked up in succession, so keep the table of the last looked-up project at hand (avoids looking up the Guid every time)
        private Guid _currentBuildId;
        private Dictionary<int, int>? _currentIndexes;
        private Dictionary<Guid, Dictionary<int, int>>? _indexesByBuild;

        public ref StatementTotal Of(Guid buildId, int statementId)
        {
            if (_currentIndexes == null || buildId != _currentBuildId)
            {
                _indexesByBuild ??= [];
                if (!_indexesByBuild.TryGetValue(buildId, out _currentIndexes))
                {
                    _indexesByBuild[buildId] = _currentIndexes = [];
                }

                _currentBuildId = buildId;
            }

            if (!_currentIndexes.TryGetValue(statementId, out var index))
            {
                if (_count == _totals.Length)
                {
                    Array.Resize(ref _totals, _totals.Length * 2);
                }

                index = _count++;
                _currentIndexes[statementId] = index;
                _totals[index].BuildId = buildId;
                _totals[index].StatementId = statementId;
            }

            return ref _totals[index];
        }

        public IReadOnlyList<TickStatementUsage> ToArray()
        {
            if (_count == 0)
            {
                return [];
            }

            var statements = new TickStatementUsage[_count];
            for (var i = 0; i < statements.Length; i++)
            {
                ref var total = ref _totals[i];
                statements[i] = new TickStatementUsage(
                    total.BuildId,
                    total.StatementId,
                    total.Hits,
                    total.CaptureNanos,
                    total.LongestCaptureNanos,
                    total.EventBytes,
                    total.LocalsBytes,
                    total.WatchExpressions == null ? [] : [.. total.WatchExpressions.Select(pair => new TickWatchExpressionUsage(pair.Key, pair.Value))]);
            }

            return statements;
        }
    }
}
