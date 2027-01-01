using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceEvents;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Models.WaitPoints;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Application.ObservationTick;

/// <summary>Integrates the runtime observation at a tick boundary and puts it in the send queue.</summary>
internal sealed class RuntimeObservationEmitter(
    ProjectRuntimeRepository projectRuntimeRepository,
    TraceEventBuffer traceEventBuffer,
    StoppedThreadRegistry stoppedThreads,
    OutboundMessageQueue queue,
    TimeProvider timeProvider,
    InstrumentationLog logger)
{
    private readonly ProjectRuntimeRepository _projectRuntimeRepository = projectRuntimeRepository;
    private readonly TraceEventBuffer _traceEventBuffer = traceEventBuffer;
    private readonly StoppedThreadRegistry _stoppedThreads = stoppedThreads;
    private readonly ExecutionNodeSender _executionNodeSender = new ExecutionNodeSender();
    private readonly OutboundMessageQueue _queue = queue;
    private readonly TimeProvider _timeProvider = timeProvider;
    private readonly InstrumentationLog _log = logger;

    private static readonly IReadOnlyDictionary<Guid, long> EmptyLosses = new Dictionary<Guid, long>();

    // Emit is called only from the single dispatch loop (single-writer), so no synchronization is needed.
    // Version of the held list in the last attempted tick (if it changed, a tick is sent even when there is no other content).
    private long _lastAttemptedStoppedVersion;

    // Start of the loss window. The buffer does not know ticks, so composing the window is the responsibility of the draining side.
    private ulong _lastEmittedTickSeq;

    // Number of the last attempted tick (carried in a tick so that the receiver finds undelivered ticks). Cycles without content are not sent, so they are not counted.
    private ulong? _lastAttemptedTickSeq;

    /// <summary>Number of the last tick that was attempted to be sent (carried in the end signal). null if none has been attempted yet.</summary>
    public ulong? LastAttemptedTickSeq => _lastAttemptedTickSeq;

    // The applied report (on the receiving thread) reads it, so it is passed with Volatile even though there is a single writer. Held as long because netstandard2.0 has no Volatile for ulong.
    private long _lastIssuedTickSeq;

    /// <summary>Number of the last issued tick (also counts cycles that were not sent because there was no content). 0 if there is none yet.</summary>
    public ulong LastIssuedTickSeq => (ulong)Volatile.Read(ref _lastIssuedTickSeq);

    // The longest cycle since the last tick was sent, and the cycle interval (carried in the usage). The writer is the single dispatch loop.
    private TimeSpan _longestCycleSinceLastTick;
    private TimeSpan _cycleInterval;

    /// <summary>Reports the time taken by the finished cycle (called by the dispatch loop every cycle). The longest one is carried in the usage of the next tick sent.</summary>
    public void ReportCycle(TimeSpan elapsed, TimeSpan interval)
    {
        _cycleInterval = interval;
        if (elapsed > _longestCycleSinceLastTick)
        {
            _longestCycleSinceLastTick = elapsed;
        }
    }

    /// <summary>Called after reconnecting (makes the nodes be resent).</summary>
    public void ResendExecutionNodesFromNow() => _executionNodeSender.ForgetSent();

    /// <summary>Assembles one tick and puts it in the send queue. Does not enqueue if there is no content.</summary>
    /// <remarks>
    /// Exceptions during assembly are not caught. What was drained from the buffer is lost together with that tick, so the tick is counted as "attempted", and
    /// the receiver finds it as a loss from the previous number in the next tick (even the failure of a single project drops the whole tick; this turns a loss of unknown count into a loss of known range).
    /// </remarks>
    public void Emit(ulong tickSeq)
    {
        Volatile.Write(ref _lastIssuedTickSeq, (long)tickSeq);
        var allProjects = _projectRuntimeRepository.GetAll();

        if (allProjects.Count == 0)
            return;

        try
        {
            EmitCore(tickSeq, allProjects);
        }
        catch
        {
            _lastAttemptedTickSeq = tickSeq;
            throw;
        }
    }

    private void EmitCore(ulong tickSeq, ICollection<ProjectRuntimeState> allProjects)
    {
        var executionActivitySnapshots = new List<ProjectExecutionActivitySnapshot>();
        var traceEventDrainResult = _traceEventBuffer.DrainAll();
        var traceEvents = traceEventDrainResult.Records;
        var stopped = _stoppedThreads.Snapshot();
        Dictionary<Guid, long>? internalLosses = null;

        // A tick that carries a trace event also carries the execution mark of its statement. The executing side writes in the order mark → trace event, so if the collection of the previous tick falls between them,
        // only the mark is carried in the previous tick. The order is drain (above) → mark (here) → collect (below), so a mark set here always goes into this tick.
        MarkStatementsOf(traceEvents);

        foreach (var projectState in allProjects)
        {
            var snapshot = CollectProjectExecutionActivity(projectState);
            if (snapshot != null)
            {
                executionActivitySnapshots.Add(snapshot);
            }

            var internalLossCount = projectState.CollectInternalLossCount();
            if (internalLossCount > 0)
            {
                (internalLosses ??= new Dictionary<Guid, long>())[projectState.BuildId] = internalLossCount;
            }
        }

        // The window is "from the tick after the previous emit to the current tick" (both ends included). The buffer does not know ticks, so composing the window is the responsibility of the draining side.
        var sourceLossWindow = new SourceLossWindow(
            traceEventDrainResult.DroppedByProject,
            (IReadOnlyDictionary<Guid, long>?)internalLosses ?? EmptyLosses,
            _lastEmittedTickSeq + 1,
            tickSeq);
        _lastEmittedTickSeq = tickSeq;

        if (internalLosses != null)
        {
            foreach (var pair in internalLosses)
            {
                _log.Warning($"Observations were dropped or truncated by an RTD internal inconsistency (the rewritten code and the Instrumentation Map disagree): BuildId={pair.Key}, Count={pair.Value}, TickSeq={tickSeq}");
            }
        }

        if (sourceLossWindow.DroppedTraceEventsByProject.Count > 0)
        {
            _log.Warning($"Trace events were dropped before ObservationTick: DroppedTraceEvents={traceEventDrainResult.TotalDroppedCount}, TotalDroppedTraceEvents={_traceEventBuffer.DroppedCount}, TickSeq={tickSeq}");
        }

        var stoppedChanged = stopped.Version != _lastAttemptedStoppedVersion;
        if (executionActivitySnapshots.Count == 0
            && traceEvents.Count == 0
            && !stoppedChanged
            && !sourceLossWindow.HasDrops)
            return;

        // Take the pair of wall clock and monotonic clock only once, here, and use it as the anchor for converting the times of trace events (monotonic clock values).
        var timestamp = _timeProvider.GetUtcNow();
        var timeAnchor = MonotonicTimeAnchor.Capture(timestamp);
        var message = ObservationTickMessageConverter.Convert(
            tickSeq, timestamp, timeAnchor, executionActivitySnapshots, traceEvents, stopped.Threads, sourceLossWindow);
        _executionNodeSender.AppendNodesOf(tickSeq, traceEvents, stopped.Threads, message);
        if (_lastAttemptedTickSeq is { } previousTickSeq)
        {
            message.PreviousTickSeq = previousTickSeq;
        }

        _lastAttemptedTickSeq = tickSeq;
        _lastAttemptedStoppedVersion = stopped.Version;

        // Put in the usage before measuring the size (so that it is included in the check of the message limit). The size field has a fixed length, so writing it after measuring does not change the size of the message.
        var usage = ObservationUsageMessageConverter.Convert(
            traceEvents,
            traceEvents.Count + traceEventDrainResult.TotalDroppedCount,
            _traceEventBuffer.Capacity,
            ObservationTickSizeLimiter.MaxTickBytes,
            _longestCycleSinceLastTick,
            _cycleInterval);
        _longestCycleSinceLastTick = TimeSpan.Zero;
        if (traceEvents.Count > 0)
        {
            usage.TickBytes = 0;
        }

        message.Usage = usage;
        var tickBytes = ObservationTickSizeLimiter.Measure(message);
        if (tickBytes is { } measuredTickBytes)
        {
            usage.TickBytes = (uint)measuredTickBytes;
        }

        // A tick over the receiving side's message limit gets the whole connection closed. Remove the excess trace events and carry them as a loss in the same tick (nodes and the list are not removed).
        var oversizedTraceEvents = ObservationTickSizeLimiter.TrimTraceEvents(
            message, tickBytes, ObservationTickSizeLimiter.MaxTickBytes, sourceLossWindow.FromTickSeq, sourceLossWindow.ToTickSeq);
        if (oversizedTraceEvents > 0)
        {
            _log.Warning($"Trace events were dropped to keep ObservationTick within the message size limit: DroppedTraceEvents={oversizedTraceEvents}, SentTraceEvents={message.TraceEvents.Count}, TickSeq={tickSeq}");
        }

        _queue.Enqueue(message);

        // The log at the constant tick rate (10 times per second) is kept because it is useful for checking flushes during development,
        // but it is guarded by IsEnabled so that the cost of the aggregation (LINQ) is not paid when disabled
        if (_log.IsEnabled)
        {
            var totalBits = message.ExecutionActivitySnapshots.Sum(p => p.ExecutedBits.Count);
            _log.Debug($"Enqueued ObservationTick: Projects={executionActivitySnapshots.Count}, TotalBits={totalBits}, TraceEvents={message.TraceEvents.Count}, StoppedThreads={message.StoppedThreads.Count}, DroppedTraceEvents={traceEventDrainResult.TotalDroppedCount}, TickSeq={message.TickSeq}");
        }
    }

    /// <summary>Sets the execution mark on the statements of the drained trace events for which the statement can be said to have run at that time (hits, wait starts).</summary>
    /// <remarks>Wait ends are excluded (the statement was executed at the time of the wait start, which can be many ticks earlier).</remarks>
    private void MarkStatementsOf(IReadOnlyList<TraceEventRecord> traceEvents)
    {
        ProjectRuntimeState? projectState = null;
        for (var i = 0; i < traceEvents.Count; i++)
        {
            var traceEvent = traceEvents[i];
            if (traceEvent.Kind == TraceEventKind.WaitEnd)
            {
                continue;
            }

            // Consecutive trace events are often of the same project, so look it up again only when the project changes.
            if (projectState == null || projectState.BuildId != traceEvent.BuildId)
            {
                projectState = _projectRuntimeRepository.GetByBuildId(traceEvent.BuildId);
            }

            projectState?.MarkStatementExecuted(traceEvent.StatementId);
        }
    }

    private static ProjectExecutionActivitySnapshot? CollectProjectExecutionActivity(ProjectRuntimeState projectState)
    {
        // CollectExecutionActivitySnapshot is an operation that collects (clears) the state of the aggregate, so it stays here;
        // only repacking the collected result into a message is left to Conversion.
        var snapshot = projectState.CollectExecutionActivitySnapshot();
        if (snapshot == null)
            return null;

        return ObservationTickMessageConverter.ConvertProjectExecutionActivitySnapshot(projectState.BuildId, snapshot);
    }

}
