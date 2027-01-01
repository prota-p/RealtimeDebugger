using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Session;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public.Notices;

namespace RealtimeDebugger.Observation.Application.Problems;

/// <summary>
/// Dispatcher of the marks (scoped to the whole run) for observations that arrived but could not be put in the record of the run. If the run is known, adds the mark to the model of the run and rewrites run-info;
/// if there is no run that can carry the mark, makes it a Notice addressed to the debugger. The caller only passes the reason and the address (process, connection, run); this decides which of the two it becomes.
/// </summary>
/// <remarks>
/// A mark is a fact that never disappears, so it is placed in the sequence of facts, and no Notice is issued when there is a run. The API and the screen read the model of the run.
/// Added only once per reason × BuildId (the scope is the whole run, so it is not counted per tick). Called from the tick processing thread, so the rewrite of run-info (IO) is started without waiting for it.
/// A Notice is issued once per address (connection or run) × reason (bounded by the number of connections and runs; entries of addresses that are gone are not removed).
/// </remarks>
internal sealed class UnrecordedObservationReporter(
    ILogger<UnrecordedObservationReporter> logger,
    NoticeStore notices,
    SessionRunManifestWriter sessionRunManifestWriter,
    ProcessRepository processRepository) : ISessionOutputGapReporter
{
    private readonly ILogger<UnrecordedObservationReporter> _log = logger;

    private readonly ConcurrentDictionary<(Guid Address, UnrecordedObservationReason Reason), byte> _reportedWithoutRun = new();

    /// <summary>Adds a mark to the run. Rewrites run-info if the reason × BuildId is new.</summary>
    [Governance.LeavesMark]
    public void Report(ObservedProcess process, UnrecordedObservation unrecorded, string detail)
    {
        if (!process.TryAddUnrecorded(unrecorded))
        {
            return;
        }

        _log.LogWarning(
            "Observation is not recorded in the run: RunId={RunId}, Reason={Reason}, BuildId={BuildId}, FirstTick={FirstTick}. {Detail}",
            process.RunId, unrecorded.Reason, unrecorded.BuildId, unrecorded.FirstTickSeq, detail);

        _ = sessionRunManifestWriter.OnRunInfoChangedAsync(process);
    }

    /// <summary>Something that arrived from a connection was not recorded. A mark on the run if the run of the connection is known; a Notice if there is no process registration (once per connection × reason).</summary>
    [Governance.LeavesMark]
    public void ReportForConnection(Guid clientId, UnrecordedObservation unrecorded, string detail)
    {
        var process = processRepository.GetByWebSocketClientId(clientId);
        if (process != null)
        {
            Report(process, unrecorded, detail);
            return;
        }

        ReportWithoutRun(clientId, runId: null, unrecorded, $"{detail} The connection has no process registration, so no run carries this mark.");
    }

    /// <summary>Puts a mark on a run by naming it. If there is no connected or kept run (a run that ended with the end signal is not kept), a Notice addressed to that run (once per run × reason).</summary>
    [Governance.LeavesMark]
    public void ReportForRun(Guid runId, UnrecordedObservation unrecorded, string detail)
    {
        var process = processRepository.FindRunIncludingDisconnected(runId);
        if (process != null)
        {
            Report(process, unrecorded, detail);
            return;
        }

        ReportWithoutRun(runId, runId, unrecorded, $"{detail} The run is no longer kept, so the mark could not be added to it.");
    }

    [Governance.LeavesMark]
    public void ReportNotWrittenToSession(Guid runId, Guid? buildId, string? projectName, string detail)
        => ReportForRun(runId, new UnrecordedObservation(UnrecordedObservationReason.NotWrittenToSession, buildId, projectName, FirstTickSeq: null), detail);

    /// <summary>There is no run that can carry the mark. Issues the mark (Notice) first, and writes the log afterwards.</summary>
    [Governance.LeavesMark]
    private void ReportWithoutRun(Guid address, Guid? runId, UnrecordedObservation unrecorded, string detail)
    {
        if (!_reportedWithoutRun.TryAdd((address, unrecorded.Reason), 0))
        {
            return;
        }

        notices.Report(NoticeKind.ObservationNotRecorded, runId: runId, buildId: unrecorded.BuildId, detail: detail);
        _log.LogWarning(
            "Observation is not recorded and no run carries the mark: Address={Address}, Reason={Reason}, BuildId={BuildId}. {Detail}",
            address, unrecorded.Reason, unrecorded.BuildId, detail);
    }
}
