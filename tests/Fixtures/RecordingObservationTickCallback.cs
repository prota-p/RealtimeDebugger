using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationTick;

namespace RealtimeDebugger.Tests.Fixtures;

/// <summary>
/// A callback for integration tests that records received ObservationTicks by project activity / TraceHit / wait event.
/// The test body polls each snapshot to verify the expected reception.
/// </summary>
internal sealed class RecordingObservationTickCallback : IObservationTickCallback
{
    private readonly object _lock = new();
    private readonly List<RecordedObservationTickProjectActivity> _updates = [];
    private readonly List<RecordedTraceHit> _traceHits = [];
    private readonly List<TraceEventEntry> _waitEvents = [];

    public IReadOnlyList<RecordedObservationTickProjectActivity> Updates
    {
        get
        {
            lock (_lock)
            {
                return _updates.ToList();
            }
        }
    }

    public IReadOnlyList<RecordedTraceHit> TraceHits
    {
        get
        {
            lock (_lock)
            {
                return _traceHits.ToList();
            }
        }
    }

    /// <summary>The events of wait starts and ends (in arrival order).</summary>
    public IReadOnlyList<TraceEventEntry> WaitEvents
    {
        get
        {
            lock (_lock)
            {
                return _waitEvents.ToList();
            }
        }
    }

    public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
    {
        var traceHits = observationTickUpdate.Events.OfType<TraceHitEntry>()
            .Select(traceHit => new RecordedTraceHit(
                observationTickUpdate.ProcessId,
                observationTickUpdate.TickSeq,
                observationTickUpdate.Timestamp,
                traceHit.BuildId,
                traceHit.StatementId,
                traceHit.ThreadId,
                traceHit.Locals,
                traceHit.WatchExpressions))
            .ToList();
        var waitEvents = observationTickUpdate.Events.Where(traceEvent => traceEvent is not TraceHitEntry).ToList();

        foreach (var projectActivity in observationTickUpdate.EnumerateProjectActivities())
        {
            var fileLastHitSeqByIndex = new Dictionary<int, ulong>();
            var statementLastHitSeqById = new Dictionary<int, ulong>();

            foreach (var (fileIndex, lastHitSeq) in projectActivity.EnumerateFiles())
            {
                fileLastHitSeqByIndex[fileIndex] = lastHitSeq;

                foreach (var (statementId, statementLastHitSeq) in projectActivity.EnumerateStatements(fileIndex))
                {
                    statementLastHitSeqById[statementId] = statementLastHitSeq;
                }
            }

            lock (_lock)
            {
                _updates.Add(new RecordedObservationTickProjectActivity(
                    projectActivity.BuildId,
                    observationTickUpdate.TickSeq,
                    observationTickUpdate.Timestamp,
                    fileLastHitSeqByIndex,
                    statementLastHitSeqById));
            }
        }

        if (traceHits.Count > 0)
        {
            lock (_lock)
            {
                _traceHits.AddRange(traceHits);
            }
        }

        if (waitEvents.Count > 0)
        {
            lock (_lock)
            {
                _waitEvents.AddRange(waitEvents);
            }
        }
    }
}

internal sealed record RecordedObservationTickProjectActivity(
    Guid BuildId,
    ulong TickSeq,
    DateTimeOffset Timestamp,
    IReadOnlyDictionary<int, ulong> FileLastHitSeqByIndex,
    IReadOnlyDictionary<int, ulong> StatementLastHitSeqById);

internal sealed record RecordedTraceHit(
    int? ProcessId,
    ulong TickSeq,
    DateTimeOffset Timestamp,
    Guid BuildId,
    int StatementId,
    int ThreadId,
    IReadOnlyList<VariableNode> Locals,
    IReadOnlyList<VariableNode> WatchExpressions);
