using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using RealtimeDebugger.Observation.Application.Conversion;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Domain.Models.ObservationConfiguration;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.Messages;
using RealtimeDebugger.Protocol.InstrumentationMap;
using RealtimeDebugger.Protocol.Messages.Encoding;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Services;

namespace RealtimeDebugger.Observation.Application.ObservationTick;

/// <summary>Folds one tick of the debuggee into the record (Flight Recorder), and distributes it to the readers (the session writers, the UI).</summary>
/// <remarks>
/// Never silent when discarding a received observation. The scope of the mark is decided by the attribution known at the time of discarding:
/// a loss whose project is known is an Observation Loss of that project (origin debugger); a record whose project is unknown (a broken BuildId), an unregistered BuildId, a broken tick, and an exception in processing are
/// a mark on the whole run (<see cref="UnrecordedObservation"/>); a connection whose run is unknown is a Notice addressed to the debugger. One fact is never duplicated per project.
/// </remarks>
internal sealed class ObservationTickProcessor(
    ILogger<ObservationTickProcessor> logger,
    ProcessRepository processRepository,
    UnrecordedObservationReporter unrecordedObservationReporter,
    NoticeStore notices,
    ObservationConfigurationRegistry acceptedObservationConfiguration,
    DebuggerHostOptions options)
{
    // The range that DateTimeOffset.FromUnixTimeMilliseconds accepts (0001-01-01 to 9999-12-31).
    private const long MinUnixTimeMilliseconds = -62_135_596_800_000;
    private const long MaxUnixTimeMilliseconds = 253_402_300_799_999;

    private readonly ILogger<ObservationTickProcessor> _log = logger;
    private readonly ProcessRepository _processRepository = processRepository;
    private readonly UnrecordedObservationReporter _unrecordedObservationReporter = unrecordedObservationReporter;
    private readonly ObservationConfigurationRegistry _acceptedObservationConfiguration = acceptedObservationConfiguration;

    private static readonly IReadOnlyDictionary<int, HeldStatement> NoHeld = new Dictionary<int, HeldStatement>();

    // Already-reported flags so that version mismatch warnings are not emitted at the tick rate (the mark is left on every tick; only the log is limited to once). Concurrent implementations because calls come from multiple receive loops, one per process.
    private readonly ConcurrentDictionary<(Guid RunId, Guid BuildId), byte> _warnedUnknownTraceEventKinds = new();
    private readonly ConcurrentDictionary<(Guid RunId, Guid BuildId), byte> _warnedOversizedExecutedBits = new();

    private IObservationTickCallback? _observationTickCallback;

    public void SetObservationTickCallback(IObservationTickCallback? callback)
    {
        _observationTickCallback = callback;
    }

    /// <summary>The connection (client id) represents the sending process. The message has no process id.</summary>
    public void Process(Guid clientId, ObservationTickMessage message)
    {
        var process = _processRepository.GetByWebSocketClientId(clientId);
        if (process == null)
        {
            // The debuggee sends its registration before observations, but this arrives if the registration was rejected, or rarely if the processing order is swapped. The run is unknown, so the dispatcher makes it a Notice.
            _unrecordedObservationReporter.ReportForConnection(
                clientId,
                new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, BuildId: null, ProjectName: null, FirstTickSeq: null),
                "Observation ticks from this connection are not recorded.");
            return;
        }

        try
        {
            ProcessTick(process, message);
        }
        catch (Exception ex)
        {
            // How far it was recorded is unknown, so make it a mark on the whole run (only the first time; the log is left every time).
            _unrecordedObservationReporter.Report(
                process,
                new UnrecordedObservation(
                    UnrecordedObservationReason.TickProcessingFailed,
                    BuildId: null,
                    ProjectName: null,
                    TickSeqLimit.IsValid(message.TickSeq) ? message.TickSeq : null),
                ex.Message);
            _log.LogError(ex, "Failed to process ObservationTickMessage: RunId={RunId}, TickSeq={TickSeq}", process.RunId, message.TickSeq);
        }
    }

    private void ProcessTick(ObservedProcess process, ObservationTickMessage message)
    {
        // A number of impossible size (more than 100 years' worth) means a broken or fake peer. Do not accept it as a fact (discard the tick and leave a mark on the run).
        if (!TickSeqLimit.IsValid(message.TickSeq))
        {
            ReportInvalidTick(process, tickSeq: null, $"Tick number is out of range: {message.TickSeq}");
            return;
        }

        // Discard a tick without a time, without letting it claim the default value (the year 1970).
        if (!message.HasTimestampUnixMs || message.TimestampUnixMs is < MinUnixTimeMilliseconds or > MaxUnixTimeMilliseconds)
        {
            ReportInvalidTick(process, message.TickSeq, $"Tick timestamp is out of range: {message.TimestampUnixMs}");
            return;
        }

        if (!AcceptTickSeq(process, message))
        {
            return;
        }

        var tickSeq = message.TickSeq;
        var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(message.TimestampUnixMs);

        // Losses carried on the tick (Source Loss of the debuggee, and what was discarded here). They reach the record and the readers in the same sequence.
        var losses = new List<ObservationLossEntry>(message.SourceLosses.Count);
        var activeProjects = UpdateExecutionActivity(process, message, timestamp, losses);
        var traceEvents = ResolveTraceEvents(process, message, losses);
        var heldByProject = ResolveStoppedThreads(process, message);
        RecordExecutionNodes(process, tickSeq, ResolveExecutionNodes(process, message), losses);
        ResolveSourceLosses(process, message, losses);
        // The current set is a fact of the debugger. It is stated by the configuration at the time the tick is processed (the first tick processed after a switch has "switched")
        var currentSet = _acceptedObservationConfiguration.Current.Accepted.CurrentSet;
        AddProjectsCarryingRecords(process, activeProjects, traceEvents, heldByProject, losses, currentSet);

        // Fold the derived state (latest recorded values, held) first, in the same place as the record, and put only its differences in the tick update.
        var latestTraceValueChanges = RecordTraceTicks(process, tickSeq, timestamp, traceEvents, heldByProject, losses, currentSet);
        if (message.Usage != null)
        {
            process.RecordUsage(TickUsageConverter.Convert(process, tickSeq, timestamp, message.Usage, traceEvents));
        }

        RemoveUnreachableExecutionNodes(process, tickSeq);
        var projectActivities = BuildProjectActivities(activeProjects, latestTraceValueChanges, tickSeq, timestamp);
        NotifyObservationTick(process, tickSeq, timestamp, projectActivities, traceEvents, losses);
    }

    /// <summary>
    /// Discards the second copy of a tick by its number, and finds ticks that did not arrive. If the tick is to be accepted, advances the number and returns true.
    /// </summary>
    /// <remarks>
    /// The sender cannot know whether a tick arrived after handing it to the OS, so it resends on reconnection. The second copy (a number at or below the last received number) is an already recorded fact, so it is discarded and is not a loss.
    /// If the tick's "number previously tried to send" is greater than the last received number, the ticks in between did not arrive (cycles without content are not sent, so a gap in the numbers is not itself a loss).
    /// </remarks>
    private bool AcceptTickSeq(ObservedProcess process, ObservationTickMessage message)
    {
        var tickSeq = message.TickSeq;
        if (message.HasPreviousTickSeq && message.PreviousTickSeq >= tickSeq)
        {
            ReportInvalidTick(process, tickSeq, $"Previous tick number {message.PreviousTickSeq} is not before tick {tickSeq}.");
            return false;
        }

        if (process.LastReceivedTickSeq is { } lastReceived)
        {
            if (tickSeq <= lastReceived)
            {
                _log.LogDebug("Dropped an already received tick (resent after reconnect): RunId={RunId}, TickSeq={TickSeq}, LastReceivedTickSeq={LastReceivedTickSeq}",
                    process.RunId, tickSeq, lastReceived);
                return false;
            }

            if (message.HasPreviousTickSeq && message.PreviousTickSeq > lastReceived)
            {
                ReportTicksNotReceived(process, lastReceived + 1, message.PreviousTickSeq);
            }
        }
        else if (message.HasPreviousTickSeq)
        {
            // The first tick of this record has a "number previously tried to send": what came before was sent to another debugger, or was lost
            // (after a restart of the debugger, or a reconnection past the time limit for keeping it). Put the window boundary here, and do not claim "complete from the start".
            // Projects registered later did not exist before this, so do not put the boundary on them (only on the projects that exist now).
            foreach (var project in process.Projects.Values)
            {
                project.FlightRecorder.MarkStartsAt(tickSeq);
            }
        }

        process.RecordReceivedTick(tickSeq);
        return true;
    }

    /// <summary>
    /// The end signal. If ticks up to the number in the signal have not arrived, puts a mark for the ticks that did not arrive. A run that received the signal does not become "ended by disconnection" even when disconnected.
    /// </summary>
    /// <remarks>Processed in the same order as ticks (compares after finishing counting the ticks that arrived before the signal).</remarks>
    public void ProcessRunEnd(Guid clientId, RunEndMessage message)
    {
        var process = _processRepository.GetByWebSocketClientId(clientId);
        if (process == null)
        {
            // It carries no observations, so nothing failed to be recorded.
            _log.LogDebug("Run end notice from a connection without a run: ClientId={ClientId}", clientId);
            return;
        }

        if (!message.HasLastTickSeq)
        {
            process.RecordEndNotice(lastTickSeq: null);
            return;
        }

        if (!TickSeqLimit.IsValid(message.LastTickSeq))
        {
            // Do not accept a signal with a broken number (the run counts as disconnected without a signal, and it is recorded that what came after the last received tick is unknown).
            ReportInvalidTick(process, tickSeq: null, $"Run end tick number is out of range: {message.LastTickSeq}");
            return;
        }

        // A run that has received no tick has no starting point to compare with (ticks from before connecting to this debugger had a different destination).
        if (process.LastReceivedTickSeq is { } lastReceived && message.LastTickSeq > lastReceived)
        {
            ReportTicksNotReceived(process, lastReceived + 1, message.LastTickSeq);
        }

        process.RecordEndNotice(message.LastTickSeq);
    }

    private void ReportTicksNotReceived(ObservedProcess process, ulong fromTickSeq, ulong toTickSeq)
        => _unrecordedObservationReporter.Report(
            process,
            new UnrecordedObservation(UnrecordedObservationReason.TicksNotReceived, BuildId: null, ProjectName: null, fromTickSeq),
            $"Ticks the debuggee tried to send did not arrive between tick {fromTickSeq} and tick {toTickSeq}.");

    private void ReportInvalidTick(ObservedProcess process, ulong? tickSeq, string detail)
        => _unrecordedObservationReporter.Report(
            process,
            new UnrecordedObservation(UnrecordedObservationReason.InvalidTick, BuildId: null, ProjectName: null, tickSeq),
            detail);

    /// <summary>An observation of an unregistered BuildId. It is certain that it belongs to none of the registered projects, so it becomes a mark on the whole run (does not cast doubt on "absent" for registered projects).</summary>
    private void ReportNotRegistered(ObservedProcess process, Guid buildId, ulong tickSeq)
        => _unrecordedObservationReporter.Report(
            process,
            new UnrecordedObservation(UnrecordedObservationReason.ProjectNotRegistered, buildId, ProjectName: null, tickSeq),
            $"Observation for a BuildId without project registration is not recorded: {buildId}");

    /// <summary>
    /// An unreadable record (the form of BuildId is broken, or the time or the waited time is missing). If BuildId is broken, which project it belongs to is also unknown. Does not happen with a proper debuggee (a broken or fake peer).
    /// Does not duplicate one fact per project; makes it one mark on the whole run (the scope is wider than the tick, but this only means not trusting "absent" within the marked scope, so it is not a lie).
    /// </summary>
    private void ReportInvalidRecord(ObservedProcess process, ulong tickSeq, string what, int count)
        => _unrecordedObservationReporter.Report(
            process,
            new UnrecordedObservation(UnrecordedObservationReason.InvalidRecord, BuildId: null, ProjectName: null, tickSeq),
            $"{count} {what} with an invalid BuildId or without a required value are not recorded (tick {tickSeq}).");

    /// <summary>Updates the accumulation and the ring of Layer 1, and returns the projects that carried activity in this tick (the unit put in the tick update).</summary>
    private List<ObservedProject> UpdateExecutionActivity(
        ObservedProcess process,
        ObservationTickMessage message,
        DateTimeOffset timestamp,
        List<ObservationLossEntry> losses)
    {
        var activeProjects = new List<ObservedProject>();
        var invalidSnapshotCount = 0;

        foreach (var projectSnapshot in message.ExecutionActivitySnapshots)
        {
            if (!projectSnapshot.HasValidBuildId)
            {
                invalidSnapshotCount++;
                continue;
            }

            var buildId = projectSnapshot.BuildIdGuid;
            var project = process.GetProject(buildId);
            if (project == null)
            {
                ReportNotRegistered(process, buildId, message.TickSeq);
                continue;
            }

            try
            {
                UpdateActivityRecords(process, project, project.InstrumentationMap, projectSnapshot.ExecutedBits, message.TickSeq, timestamp, losses);
                activeProjects.Add(project);

                _log.LogTrace("Execution activity updated for project: RunId={RunId}, BuildId={BuildId}, BitsCount={BitsCount}, TickSeq={TickSeq}",
                    process.RunId, buildId, projectSnapshot.ExecutedBits.Count, message.TickSeq);
            }
            catch (Exception ex)
            {
                losses.Add(ObservationLossEntry.FromDebugger(
                    buildId, ObservationLossKind.ExecutionActivity, ObservationLossReason.ProcessingFailed, message.TickSeq, count: 1));
                _log.LogError(ex,
                    "Failed to process execution activity snapshot for RunId={RunId}, BuildId={BuildId}",
                    process.RunId,
                    buildId);
            }
        }

        if (invalidSnapshotCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "execution activity snapshot(s)", invalidSnapshotCount);
        }

        return activeProjects;
    }

    /// <summary>
    /// Even without Layer 1 activity, puts in the tick update the projects that carried trace events or losses in this tick, and the projects whose held may change (there is a held thread, or there is held now).
    /// Otherwise the writers and the UI could not look up the project and would discard its records (readers receive records per project).
    /// </summary>
    private static void AddProjectsCarryingRecords(
        ObservedProcess process,
        List<ObservedProject> activeProjects,
        List<TraceEventEntry> traceEvents,
        Dictionary<Guid, IReadOnlyDictionary<int, HeldStatement>> heldByProject,
        List<ObservationLossEntry> losses,
        ObservationSet currentSet)
    {
        // Usually the Layer 1 activity carries all projects, so there is nothing to do.
        if (activeProjects.Count == process.Projects.Count)
        {
            return;
        }

        foreach (var project in process.Projects.Values)
        {
            if (activeProjects.Contains(project))
            {
                continue;
            }

            var buildId = project.BuildId;
            if (heldByProject.ContainsKey(buildId)
                || project.Held.Count > 0
                || project.CurrentSet?.SetId != currentSet.Id
                || traceEvents.Exists(traceEvent => traceEvent.BuildId == buildId)
                || losses.Exists(loss => loss.BuildId == buildId))
            {
                activeProjects.Add(project);
            }
        }
    }

    /// <summary>Assembles the view per project. The Layer 2 differences are looked up from the already recorded results (empty differences for a project without any).</summary>
    private static List<ObservationTickProjectActivity> BuildProjectActivities(
        List<ObservedProject> activeProjects,
        Dictionary<Guid, IReadOnlyList<LatestTraceValueChange>>? latestTraceValueChanges,
        ulong tickSeq,
        DateTimeOffset timestamp)
    {
        var projectActivities = new List<ObservationTickProjectActivity>(activeProjects.Count);
        foreach (var project in activeProjects)
        {
            IReadOnlyList<LatestTraceValueChange> changes =
                latestTraceValueChanges != null && latestTraceValueChanges.TryGetValue(project.BuildId, out var found) ? found : [];
            projectActivities.Add(new ObservationTickProjectActivity(project, tickSeq, timestamp, changes));
        }

        return projectActivities;
    }

    /// <summary>Extracts the trace events that arrived, excluding broken records, unregistered BuildIds, statements outside the Map, and trace events of an unknown kind (keeping the arrival order = the order of the numbers).</summary>
    private List<TraceEventEntry> ResolveTraceEvents(ObservedProcess process, ObservationTickMessage message, List<ObservationLossEntry> losses)
    {
        var traceEvents = new List<TraceEventEntry>(message.TraceEvents.Count);
        var invalidCount = 0;
        var outOfMapCount = 0;

        foreach (var traceEvent in message.TraceEvents)
        {
            // Treat a trace event without a time as a broken record, without letting it claim the default value (the year 1970).
            if (!traceEvent.HasValidBuildId || !traceEvent.HasTimestampUnixMicros)
            {
                invalidCount++;
                continue;
            }

            var buildId = traceEvent.BuildIdGuid;
            var project = process.GetProject(buildId);
            if (project == null)
            {
                ReportNotRegistered(process, buildId, message.TickSeq);
                continue;
            }

            // For a trace event of a statement not in the Map, it cannot be said which line it is about (an inconsistency between the rewriter and the Map). Count it as a broken record.
            if (!IsStatementInMap(project, traceEvent.StatementId))
            {
                outOfMapCount++;
                continue;
            }

            if (!TraceEventEntryConverter.HasKnownKind(traceEvent))
            {
                // A trace event of an unknown kind is a sign of a version mismatch. Leave it as a loss whose project is known (the log is written only once).
                if (_warnedUnknownTraceEventKinds.TryAdd((process.RunId, buildId), 0))
                {
                    _log.LogWarning(
                        "Trace event without a known kind is excluded from observation tick: RunId={RunId}, BuildId={BuildId}, Seq={Seq}",
                        process.RunId,
                        buildId,
                        traceEvent.Seq);
                }

                losses.Add(ObservationLossEntry.FromDebugger(
                    buildId, ObservationLossKind.TraceEvent, ObservationLossReason.UnknownTraceEventKind, message.TickSeq, count: 1));
                continue;
            }

            // Treat a wait end without the waited time as a broken record, without letting it claim 0 ms.
            if (!TraceEventEntryConverter.TryConvert(traceEvent, out var entry))
            {
                invalidCount++;
                continue;
            }

            traceEvents.Add(entry!);
        }

        if (invalidCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "trace event(s)", invalidCount);
        }

        if (outOfMapCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "trace event(s) for a statement outside the instrumentation map", outOfMapCount);
        }

        return traceEvents;
    }

    /// <summary>Turns the held list into held per project and per statement. The list arrives whole on every tick, so a registered project that is not in it has "no held threads".</summary>
    private Dictionary<Guid, IReadOnlyDictionary<int, HeldStatement>> ResolveStoppedThreads(ObservedProcess process, ObservationTickMessage message)
    {
        var threadsByProject = new Dictionary<Guid, Dictionary<int, List<HeldThread>>>();
        var invalidCount = 0;
        var outOfMapCount = 0;

        foreach (var stoppedThread in message.StoppedThreads)
        {
            if (!stoppedThread.HasValidBuildId || !stoppedThread.HasSinceUnixMicros)
            {
                invalidCount++;
                continue;
            }

            var buildId = stoppedThread.BuildIdGuid;
            var project = process.GetProject(buildId);
            if (project == null)
            {
                ReportNotRegistered(process, buildId, message.TickSeq);
                continue;
            }

            if (!IsStatementInMap(project, stoppedThread.StatementId))
            {
                outOfMapCount++;
                continue;
            }

            if (!threadsByProject.TryGetValue(buildId, out var byStatement))
            {
                threadsByProject[buildId] = byStatement = [];
            }

            if (!byStatement.TryGetValue(stoppedThread.StatementId, out var threads))
            {
                byStatement[stoppedThread.StatementId] = threads = [];
            }

            threads.Add(TraceEventEntryConverter.Convert(stoppedThread));
        }

        if (invalidCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "stopped thread(s)", invalidCount);
        }

        if (outOfMapCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "stopped thread(s) on a statement outside the instrumentation map", outOfMapCount);
        }

        var heldByProject = new Dictionary<Guid, IReadOnlyDictionary<int, HeldStatement>>(threadsByProject.Count);
        foreach (var (buildId, byStatement) in threadsByProject)
        {
            heldByProject[buildId] = byStatement.ToDictionary(
                pair => pair.Key,
                pair =>
                {
                    var threads = pair.Value.OrderBy(thread => thread.ThreadId).ToArray();
                    return new HeldStatement(pair.Key, threads, threads.Min(thread => thread.Since));
                });
        }

        return heldByProject;
    }

    /// <summary>Puts the Execution Nodes that arrived into the table of the run. Nodes discarded because of the table limit are put on the same tick as a loss of the node's project.</summary>
    private void RecordExecutionNodes(ObservedProcess process, ulong tickSeq, List<ExecutionNodeEntry> executionNodes, List<ObservationLossEntry> losses)
    {
        var evicted = process.ExecutionNodes.Record(executionNodes, tickSeq, Math.Max(options.ExecutionNodeLimitPerRun, 0));
        if (evicted.Count == 0)
        {
            return;
        }

        foreach (var group in evicted.GroupBy(node => node.BuildId))
        {
            losses.Add(ObservationLossEntry.FromDebugger(
                group.Key, ObservationLossKind.ExecutionNode, ObservationLossReason.ExecutionNodeLimit, tickSeq, group.Count()));
        }

        _log.LogWarning("Execution nodes were dropped to keep the run's node table within its limit: RunId={RunId}, Dropped={DroppedCount}, Limit={Limit}, TickSeq={TickSeq}",
            process.RunId, evicted.Count, options.ExecutionNodeLimitPerRun, tickSeq);
    }

    /// <summary>At each interval, discards from the table the nodes no longer reachable from any trace event in the window or from any held thread (not a loss: nothing points to them anymore).</summary>
    private static void RemoveUnreachableExecutionNodes(ObservedProcess process, ulong tickSeq)
    {
        if (!process.ExecutionNodes.IsSweepDue(tickSeq))
        {
            return;
        }

        // In a run that has no Layer 2 record at all, trace events before this tick exist nowhere
        var oldestRetainedTickSeq = tickSeq;
        foreach (var project in process.Projects.Values)
        {
            if (project.FlightRecorder.OldestTraceTickSeq is { } oldest)
            {
                oldestRetainedTickSeq = Math.Min(oldestRetainedTickSeq, oldest);
            }

            // A held thread emits no trace events, so its node is not resent. While it is held, treat the node as having just arrived.
            var held = project.FlightRecorder.CurrentHeld;
            if (held.Count > 0)
            {
                process.ExecutionNodes.Touch(held.Values.SelectMany(statement => statement.Threads).Select(thread => thread.ExecutionNodeId), tickSeq);
            }
        }

        process.ExecutionNodes.RemoveUnreachable(oldestRetainedTickSeq);
    }

    /// <summary>Extracts the Execution Nodes that arrived in this tick, keeping the arrival order (parents before children).</summary>
    private List<ExecutionNodeEntry> ResolveExecutionNodes(ObservedProcess process, ObservationTickMessage message)
    {
        var executionNodes = new List<ExecutionNodeEntry>(message.ExecutionNodes.Count);
        var invalidCount = 0;
        var outOfMapCount = 0;

        foreach (var executionNode in message.ExecutionNodes)
        {
            if (!executionNode.HasValidBuildId)
            {
                invalidCount++;
                continue;
            }

            var entry = TraceEventEntryConverter.Convert(executionNode);
            var project = process.GetProject(entry.BuildId);
            if (project == null)
            {
                ReportNotRegistered(process, entry.BuildId, message.TickSeq);
                continue;
            }

            // For a node whose entry statement is not in the Map, it cannot be said which method was called. A number of 0 or less cannot be told apart from "outside any node". Count them as broken records.
            if (!IsStatementInMap(project, entry.EntryStatementId) || entry.NodeId <= 0 || entry.ParentNodeId < 0 || entry.Iteration < 0)
            {
                outOfMapCount++;
                continue;
            }

            executionNodes.Add(entry);
        }

        if (invalidCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "execution node(s)", invalidCount);
        }

        if (outOfMapCount > 0)
        {
            ReportInvalidRecord(process, message.TickSeq, "execution node(s) with an entry statement outside the instrumentation map or an invalid node number", outOfMapCount);
        }

        return executionNodes;
    }

    private static bool IsStatementInMap(ObservedProject project, int statementId)
        => (uint)statementId < (uint)project.InstrumentationMap.StatementMappings.Count;

    private void ResolveSourceLosses(ObservedProcess process, ObservationTickMessage message, List<ObservationLossEntry> losses)
    {
        foreach (var sourceLoss in message.SourceLosses)
        {
            if (!sourceLoss.HasValidBuildId)
            {
                // The loss report itself is unreadable. Which project the loss belongs to is unknown, so make it a mark on the whole run.
                ReportInvalidRecord(process, message.TickSeq, "source loss report(s)", count: 1);
                continue;
            }

            var entry = ObservationLossEntryConverter.Convert(sourceLoss);
            if (process.GetProject(entry.BuildId) == null)
            {
                ReportNotRegistered(process, entry.BuildId, message.TickSeq);
                continue;
            }

            losses.Add(entry);
        }
    }

    /// <summary>Records the Layer 2 records split per project, and returns the differences of the derived state per build (null for a tick without differences). The same tick processing and the same writer as Layer 1 (UpdateActivityRecords).</summary>
    /// <remarks>The list arrives whole on every tick, so the current held is passed to every project (empty for a project not in the list). A record has held only when it differs from the current held.</remarks>
    private static Dictionary<Guid, IReadOnlyList<LatestTraceValueChange>>? RecordTraceTicks(
        ObservedProcess process,
        ulong tickSeq,
        DateTimeOffset timestamp,
        List<TraceEventEntry> traceEvents,
        Dictionary<Guid, IReadOnlyDictionary<int, HeldStatement>> heldByProject,
        List<ObservationLossEntry> losses,
        ObservationSet currentSet)
    {
        var projects = process.Projects;

        // If there are no trace events and no losses, and there are still no held threads (a steady tick), nothing changes
        if (traceEvents.Count == 0 && losses.Count == 0 && heldByProject.Count == 0 && !AnyHeldOrSetChanged(projects, currentSet))
        {
            return null;
        }

        Dictionary<Guid, IReadOnlyList<LatestTraceValueChange>>? changesByBuild = null;
        if (projects.Count == 1)
        {
            // Resolve* has dropped entries whose project is unresolved, so with a single project all entries belong to it. Skip the copies made for splitting.
            foreach (var project in projects.Values)
            {
                Collect(ref changesByBuild, project.BuildId, project.RecordTraceTick(tickSeq, timestamp, traceEvents, losses, HeldOf(heldByProject, project.BuildId), SetOf(project, currentSet)));
            }

            return changesByBuild;
        }

        foreach (var project in projects.Values)
        {
            var buildId = project.BuildId;
            Collect(
                ref changesByBuild,
                buildId,
                project.RecordTraceTick(
                    tickSeq,
                    timestamp,
                    traceEvents.FindAll(traceEvent => traceEvent.BuildId == buildId),
                    losses.FindAll(loss => loss.BuildId == buildId),
                    HeldOf(heldByProject, buildId),
                    SetOf(project, currentSet)));
        }

        return changesByBuild;

        // Create it only on a tick where the set switched (no allocation on steady ticks). Sameness is compared by id (a change of only the name is not a switch)
        static ObservationSetRef? SetOf(ObservedProject project, ObservationSet currentSet)
            => project.CurrentSet?.SetId == currentSet.Id ? null : new ObservationSetRef(currentSet.Id, currentSet.Name);

        static bool AnyHeldOrSetChanged(IReadOnlyDictionary<Guid, ObservedProject> projects, ObservationSet currentSet)
        {
            foreach (var project in projects.Values)
            {
                if (project.Held.Count > 0 || project.CurrentSet?.SetId != currentSet.Id)
                {
                    return true;
                }
            }

            return false;
        }

        static IReadOnlyDictionary<int, HeldStatement> HeldOf(Dictionary<Guid, IReadOnlyDictionary<int, HeldStatement>> heldByProject, Guid buildId)
            => heldByProject.TryGetValue(buildId, out var held) ? held : NoHeld;

        // Include only builds that changed (on steady ticks without Tracepoints, the dictionary itself is not allocated).
        static void Collect(
            ref Dictionary<Guid, IReadOnlyList<LatestTraceValueChange>>? changesByBuild,
            Guid buildId,
            IReadOnlyList<LatestTraceValueChange> changes)
        {
            if (changes.Count > 0)
            {
                (changesByBuild ??= [])[buildId] = changes;
            }
        }
    }

    private void NotifyObservationTick(
        ObservedProcess process,
        ulong tickSeq,
        DateTimeOffset timestamp,
        IReadOnlyList<ObservationTickProjectActivity> projectActivities,
        IReadOnlyList<TraceEventEntry> traceEvents,
        IReadOnlyList<ObservationLossEntry> losses)
    {
        var observationTickCallback = _observationTickCallback;
        if (observationTickCallback == null)
        {
            return;
        }

        var observationTickUpdate = new ObservationTickUpdate(
            process.ProcessId, process.RunId, process.RunStartedAt, tickSeq, timestamp, projectActivities, traceEvents, losses, process.Unrecorded, process.ExecutionNodes);

        try
        {
            observationTickUpdate.Activate();
            observationTickCallback.OnObservationTick(observationTickUpdate);
        }
        catch (Exception ex)
        {
            // A failure at each destination is left by the destination as its own loss (tickCallbackFailed for the trace-log writer). What reaches here is a failure of the distribution mechanism itself (a bug),
            // and which reader it did not reach is unknown, so report it to the run as an internal inconsistency (the first time for the same run).
            notices.ReportInternalInconsistency(
                "observation tick delivery",
                $"tick {tickSeq} may not have reached every reader (session files, screen): {ex.Message}",
                runId: process.RunId);
            _log.LogWarning(ex,
                "Observation tick callback failed for RunId={RunId}, TickSeq={TickSeq}. Continuing observation tick processing.",
                process.RunId,
                tickSeq);
        }
        finally
        {
            observationTickUpdate.Deactivate();
        }
    }

    private void UpdateActivityRecords(
        ObservedProcess process,
        ObservedProject project,
        ProjectInstrumentationMap instrumentationMap,
        IReadOnlyList<int> executedBits,
        ulong tickSeq,
        DateTimeOffset timestamp,
        List<ObservationLossEntry> losses)
    {
        var statementMappings = instrumentationMap.StatementMappings;

        // A sequence longer than the Map is cut to the Map's word count on the recording side. A legitimate debuggee does not send one, so it is a sign of a version mismatch or a broken peer.
        // The excess cannot be assigned to statements, so leave it on every tick as a Layer 1 loss of that tick (the log is written only once).
        if (executedBits.Count > StatementFlagBuffer.WordCountOf(statementMappings.Count))
        {
            losses.Add(ObservationLossEntry.FromDebugger(
                project.BuildId, ObservationLossKind.ExecutionActivity, ObservationLossReason.OversizedExecutedBits, tickSeq, count: 1));
            if (_warnedOversizedExecutedBits.TryAdd((process.RunId, project.BuildId), 0))
            {
                _log.LogWarning(
                    "Executed bits longer than the instrumentation map are truncated: RunId={RunId}, BuildId={BuildId}, Words={WordCount}, Statements={StatementCount}",
                    process.RunId,
                    project.BuildId,
                    executedBits.Count,
                    statementMappings.Count);
            }
        }

        // Record the Activity Diff (the hit bits of this tick) in the ring of the Flight Recorder. The same window and the same writer as the accumulation update.
        project.RecordActivityDiff(executedBits, tickSeq, timestamp);

        // The knowledge of the bit layout of executed_bits is in StatementFlagBuffer, shared with the encode side (no second implementation of decode).
        foreach (var statementId in StatementFlagBuffer.EnumerateSetBits(executedBits, statementMappings.Count))
        {
            var statement = statementMappings[statementId];
            project.RecordActivityHit(statement.FileId, statementId, statement.MethodId, tickSeq);
        }
    }
}
