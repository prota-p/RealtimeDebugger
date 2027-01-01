using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.ObservationTick;

namespace RealtimeDebugger.Tests.Unit.Observation.Support;

/// <summary>Imitates running a callback on the tick consumer thread.</summary>
/// <remarks>
/// The live view can be read only between Activate and Deactivate, so the callback is called at the same boundaries as the consumer.
/// The tick value, run and time are preconditions that decide where the writer writes, so the caller specifies them.
/// </remarks>
internal static class ObservationTickDelivery
{
    public static void Deliver(
        Action<ObservationTickUpdate> onObservationTick,
        ObservedProject project,
        ulong tickSeq,
        DateTimeOffset timestamp,
        Guid runId,
        DateTimeOffset runStartedAt,
        IReadOnlyList<TraceEventEntry>? events = null,
        IReadOnlyList<ObservationLossEntry>? sourceLosses = null,
        int processId = 1234,
        ExecutionNodeTable? executionNodes = null,
        IReadOnlyDictionary<int, HeldStatement>? held = null,
        ObservationSetRef? currentSet = null)
    {
        // The held list and the current set are visible to readers as the current values of the project (recorded before delivery, as in tick processing).
        if (held != null || currentSet != null)
        {
            project.RecordTraceTick(tickSeq, timestamp, [], [], held, currentSet);
        }

        // The differences of derived state are produced by recording to the Flight Recorder. This delivery helper is for verifying the writers, so they are passed empty.
        var projectActivity = new ObservationTickProjectActivity(project, tickSeq, timestamp, []);
        var update = new ObservationTickUpdate(
            processId, runId, runStartedAt, tickSeq, timestamp,
            [projectActivity], events ?? [], sourceLosses ?? [], [], executionNodes ?? new ExecutionNodeTable());

        update.Activate();
        try
        {
            onObservationTick(update);
        }
        finally
        {
            update.Deactivate();
        }
    }
}
