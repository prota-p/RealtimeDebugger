using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TraceEventKind = RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents.TraceEventKind;

namespace RealtimeDebugger.Instrumentation.Application.Conversion;

/// <summary>Converts the usage of a tick (Observation Usage) to the Protocol form. Sums the time measured per hit by statement and by thread.</summary>
/// <remarks>
/// Called only by the sending side (the single dispatch loop). The hit path only measures the time and puts it on the record; the summing happens here (no shared state is held).
/// The size (<see cref="ObservationUsage.TickBytes"/>) is written by the caller after the tick is assembled.
/// </remarks>
internal static class ObservationUsageMessageConverter
{
    /// <param name="traceEvents">Trace events drained in this tick (those discarded by overflow are not included).</param>
    /// <param name="attemptedTraceEventCount">Number of trace events that were attempted to be added (including the discarded ones).</param>
    /// <param name="longestCycle">The longest cycle since the last tick was sent.</param>
    public static ObservationUsage Convert(
        IReadOnlyList<TraceEventRecord> traceEvents,
        long attemptedTraceEventCount,
        int traceEventLimit,
        int tickByteLimit,
        TimeSpan longestCycle,
        TimeSpan cycleInterval)
    {
        var usage = new ObservationUsage
        {
            TraceEventCount = (int)Math.Min(attemptedTraceEventCount, int.MaxValue),
            TraceEventLimit = traceEventLimit,
            TickByteLimit = (uint)tickByteLimit,
            LongestCycleNanos = ToNanos(longestCycle),
            CycleIntervalNanos = ToNanos(cycleInterval),
        };

        AddCaptureTimes(usage, traceEvents);
        return usage;
    }

    private static void AddCaptureTimes(ObservationUsage usage, IReadOnlyList<TraceEventRecord> traceEvents)
    {
        Dictionary<(Guid BuildId, int StatementId), (long Total, long Longest)>? byStatement = null;
        Dictionary<int, long>? byThread = null;
        for (var i = 0; i < traceEvents.Count; i++)
        {
            var traceEvent = traceEvents[i];
            if (traceEvent.Kind != TraceEventKind.Hit)
            {
                continue;
            }

            var ticks = traceEvent.CaptureTicks;
            var statementKey = (traceEvent.BuildId, traceEvent.StatementId);
            byStatement ??= new Dictionary<(Guid, int), (long, long)>();
            byStatement[statementKey] = byStatement.TryGetValue(statementKey, out var statement)
                ? (statement.Total + ticks, Math.Max(statement.Longest, ticks))
                : (ticks, ticks);

            byThread ??= new Dictionary<int, long>();
            byThread[traceEvent.ThreadId] = byThread.TryGetValue(traceEvent.ThreadId, out var thread) ? thread + ticks : ticks;
        }

        if (byStatement == null)
        {
            return;
        }

        // Do not repeat the project id (16 bytes) on every statement row
        var projects = new Dictionary<Guid, ProjectCaptureTime>();
        foreach (var pair in byStatement)
        {
            if (!projects.TryGetValue(pair.Key.BuildId, out var project))
            {
                project = new ProjectCaptureTime { BuildIdGuid = pair.Key.BuildId };
                projects.Add(pair.Key.BuildId, project);
                usage.CaptureTimes.Add(project);
            }

            project.Statements.Add(new StatementCaptureTime
            {
                StatementId = pair.Key.StatementId,
                TotalNanos = TicksToNanos(pair.Value.Total),
                LongestNanos = TicksToNanos(pair.Value.Longest),
            });
        }

        foreach (var pair in byThread!)
        {
            usage.ThreadCaptureTimes.Add(new ThreadCaptureTime { ThreadId = pair.Key, TotalNanos = TicksToNanos(pair.Value) });
        }
    }

    private static long TicksToNanos(long stopwatchTicks)
        => (long)(stopwatchTicks * (1_000_000_000.0 / Stopwatch.Frequency));

    private static long ToNanos(TimeSpan time) => time.Ticks * 100L;
}
