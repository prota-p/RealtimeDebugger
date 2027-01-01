using RealtimeDebugger.Instrumentation.Infrastructure.Logger;
using RealtimeDebugger.Instrumentation.Application.Conversion;
using RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Instrumentation.Infrastructure.Messaging;
using RealtimeDebugger.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace RealtimeDebugger.Instrumentation.Application.Control;

/// <summary>Receives the <see cref="ObservationConfigurationMessage"/> that arrives at the Debuggee from the Debugger. InspectRequest is received by <see cref="Inspect.InspectEvaluationService"/>.</summary>
/// <param name="lastIssuedTickSeq">Reads the number of the last issued tick (a guide value carried in the applied report).</param>
internal sealed class DebuggeeControlMessageHandler(
    InstrumentationLog logger,
    ProjectRuntimeRepository projectRuntimeRepository,
    TraceValueExpressionCompiler traceValueExpressionCompiler,
    TraceValueInspectionService traceValueInspectionService,
    WebSocketObservationChannel observationChannel,
    WaitPointGateController waitPointGateController,
    Func<ulong> lastIssuedTickSeq)
{
    private readonly InstrumentationLog _log = logger;
    private readonly ProjectRuntimeRepository _projectRuntimeRepository = projectRuntimeRepository;
    private readonly TraceValueExpressionCompiler _traceValueExpressionCompiler = traceValueExpressionCompiler;
    private readonly TraceValueInspectionService _traceValueInspectionService = traceValueInspectionService;
    private readonly WebSocketObservationChannel _observationChannel = observationChannel;
    private readonly WaitPointGateController _waitPointGateController = waitPointGateController;
    private readonly Func<ulong> _lastIssuedTickSeq = lastIssuedTickSeq;

    /// <summary>Applies one configuration message and returns an applied report for each build.</summary>
    /// <remarks>
    /// Runs serially on the receive loop, one message at a time (single-writer). The executing side reads without locking, so the switch is not fully atomic.
    /// The time-consuming compilation of expressions is finished first for all projects, to shorten the switch that follows (a series of reference swaps).
    /// </remarks>
    public async Task HandleAsync(ObservationConfigurationMessage message)
    {
        if (message == null)
            throw new ArgumentNullException(nameof(message));

        _log.Debug($"Received ObservationConfigurationMessage: Revision={message.Revision}, ProjectCount={message.ProjectSnapshots.Count}");

        // 1) Prepare: skip unregistered projects with only a warning, and compile the expressions of the projects that were found (not yet in effect)
        var prepared = new List<PreparedProject>(message.ProjectSnapshots.Count);
        foreach (var snapshot in message.ProjectSnapshots)
        {
            var buildId = snapshot.BuildIdGuid;
            var projectState = _projectRuntimeRepository.GetByBuildId(buildId);
            if (projectState == null)
            {
                _log.Warning($"Project runtime state was not found for configuration snapshot. BuildId={buildId}");
                continue;
            }

            var watchExpressions = projectState.PrepareWatchExpressionSnapshot(WatchExpressionSnapshotConverter.ConvertEntries(snapshot), _traceValueExpressionCompiler, _traceValueInspectionService);
            prepared.Add(new PreparedProject(projectState, snapshot, watchExpressions, WaitPointSnapshotConverter.ConvertEntries(snapshot)));
        }

        // 2) Switch: expressions → Tracepoints (node entries → enabling hits) → waits. Expressions come first so that the values of the expressions are attached when hits start to appear
        foreach (var project in prepared)
        {
            project.State.CommitWatchExpressionSnapshot(project.WatchExpressions);
            project.State.ApplyTracepointSnapshot(project.Snapshot.EnabledTracepointBits, project.Snapshot.LocalsNotRecordedBits);

            // Apply in the order gate → configuration. The gate exists before the decision of a new entry (with a wait) is observed,
            // so no hit slips through a window where "the configuration exists but the gate does not". The reverse window on removal is safe: Wait passes immediately when there is no gate
            _waitPointGateController.ApplySnapshot(project.State, project.WaitPoints);
            project.State.ApplyWaitPointSnapshot(project.WaitPoints);
        }

        // 3) Report: carry the tick number read after every switch is done
        var appliedTickSeq = _lastIssuedTickSeq();
        foreach (var project in prepared)
        {
            var buildId = project.State.BuildId;
            var results = project.WatchExpressions.Results;
            var acceptedCount = 0;
            foreach (var result in results)
            {
                if (result.IsAccepted)
                {
                    acceptedCount++;
                    continue;
                }

                _log.Warning($"Rejected watch expression entry. BuildId={buildId}, StatementId={result.StatementId}, Expression={result.Expression}, Status={result.Status}, Error={result.ErrorSummary}");
            }

            _log.Debug($"Applied configuration snapshot. Revision={message.Revision}, BuildId={buildId}, EnabledBitWords={project.Snapshot.EnabledTracepointBits.Count}, AcceptedWatchExpressions={acceptedCount}, RejectedWatchExpressions={results.Count - acceptedCount}, WaitPoints={project.WaitPoints.Count}, AppliedTickSeq={appliedTickSeq}");

            var applied = ObservationConfigurationAppliedMessageConverter.Convert(buildId, message.Revision, appliedTickSeq, results);
            try
            {
                await _observationChannel.SendAsync(applied).ConfigureAwait(false);
            }
#pragma warning disable RTD1801 // For a request that cannot be answered, the requesting debugger answers at its wait limit
            catch (Exception ex)
#pragma warning restore RTD1801
            {
                // Even if the report cannot be returned, continuing observation on the debuggee side takes priority (it is an asynchronous notification, and the debugger does not wait for it synchronously).
                _log.Warning(ex, $"Failed to send ObservationConfigurationApplied: Revision={message.Revision}, BuildId={buildId}");
            }
        }
    }

    private readonly struct PreparedProject(
        ProjectRuntimeState state,
        ProjectObservationConfigurationSnapshot snapshot,
        PreparedWatchExpressionSnapshot watchExpressions,
        IReadOnlyList<WaitPointRuntimeEntry> waitPoints)
    {
        public ProjectRuntimeState State { get; } = state;

        public ProjectObservationConfigurationSnapshot Snapshot { get; } = snapshot;

        public PreparedWatchExpressionSnapshot WatchExpressions { get; } = watchExpressions;

        public IReadOnlyList<WaitPointRuntimeEntry> WaitPoints { get; } = waitPoints;
    }
}
