using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using RealtimeDebugger.Observation.Application.Files;
using RealtimeDebugger.Observation.Application.ObservationTick;
using RealtimeDebugger.Observation.Application.Problems;
using RealtimeDebugger.Observation.Domain.Models.FlightRecorder;
using RealtimeDebugger.Observation.Domain.Models.Processes;
using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Domain.Models.Usage;
using RealtimeDebugger.Observation.Public;
using RealtimeDebugger.Observation.Public.ObservationTick;
using RealtimeDebugger.Protocol.InstrumentationMap;

namespace RealtimeDebugger.Observation.Application.Session;

/// <summary>Service that appends the Layer 2 Execution Facts (the time series of TraceHit) to tick range chunks in `.rtd/session/runs/&lt;run&gt;/projects/&lt;folder of the Key&gt;/&lt;BuildId&gt;/trace-log/`.</summary>
/// <remarks>
/// Inside the tick window it only puts immutable <see cref="TraceHitEntry"/> into a bounded queue; position resolution, serialization, and append IO are done in a single consumer task.
/// If the queue overflows, items are discarded and written to the output as loss rows (type:"lost") (recording.md「欠損の記録方針」).
/// Chunks are cut at absolute tick boundaries and at the next tick after exceeding the size limit, and deleted from the oldest beyond the retained count (rows are never discarded because of size).
/// It writes only to the folder of its own run × build (configuration-persistence.md「観測事実の識別子と名前」).
/// </remarks>
internal sealed partial class TraceLogSessionWriter(
    ILogger<TraceLogSessionWriter> logger,
    DebuggerHostOptions options,
    ISessionFileWriter fileWriter,
    ISessionOutputGapReporter? sessionOutputGapReporter = null,
    ProcessRepository? processRepository = null) : IObservationTickCallback, IAsyncDisposable
{
    private const int MaxBatchSize = 256;

    private readonly ILogger<TraceLogSessionWriter> _log = logger;

    // Protects: transitions of _acceptingWrites / _started / _disposed.
    // Does not protect: the dictionaries only for the tick thread (below), and the state only for the consumer.
    private readonly Lock _lifecycleGate = new();

    // Protects: running the body of DisposeAsync once, and later calls waiting for its completion.
    private readonly SemaphoreSlim _disposeGate = new(1, 1);

    // Overflow queue only for state rows (held = the held list, currentSet = the current set) (used only when the bounded queue is full).
    // Unlike trace event rows, held rows are never dropped: the list is a state, and if one is dropped the reader mistakes it for "still held", with
    // no chance of correction until the list changes next. It is unbounded, but held rows appear only for ticks where the list changed, so little accumulates.
    private readonly ConcurrentQueue<TraceLogQueueItem> _overflowHeld = new();

    // Only for the tick thread. The held last queued per run × build (a held row is written only when it changed).
    private readonly Dictionary<(Guid RunId, Guid BuildId), IReadOnlyDictionary<int, HeldStatement>> _lastHeldByBuild = [];

    // Only for the tick thread. Id of the current set last queued per run × build (a currentSet row is written only when it was switched).
    private readonly Dictionary<(Guid RunId, Guid BuildId), string> _lastSetIdByBuild = [];

    // Protects: _pendingLost (the only mutable state shared between threads; the tick thread counts and the consumer takes over).
    // The key is the unit of aggregating losses = the run × build they belong to. origin / reason are also in the key:
    // folding losses with different places and reasons of discarding into one window would leave the reader unable to choose what to do.
    private readonly Lock _lostGate = new();
    private readonly Dictionary<(Guid RunId, Guid BuildId, LostOrigin Origin, LostReason Reason, LostKind? Kind, ulong? FirstSeq), LostWindow> _pendingLost = [];

    // Only the tick thread writes it. The writing consumer also reads it (node rows need the Map and Key of the node's project). Entries of ended runs are not deleted either (the count is bounded by runs × builds).
    private readonly ConcurrentDictionary<(Guid RunId, Guid BuildId), ProjectWriterRef> _projectsByBuild = new();
    private readonly HashSet<(Guid RunId, Guid BuildId)> _warnedUnknownBuilds = [];

    // run × builds excluded from the output because the destination does not stay under the session (remembered so as not to reassemble per tick, and to report only once).
    private readonly HashSet<(Guid RunId, Guid BuildId)> _excludedRunBuilds = [];

    // Only for the consumer task (no lock needed). key = (RunId, BuildId).
    private readonly Dictionary<(Guid RunId, Guid BuildId), ProjectChunkState> _chunkStates = [];

    // The writer loop stopped with an unexpected failure. Later ticks are not queued, and the projects that carried them become marks on the run (only once each, by the already-reported set only for the tick thread).
    private volatile bool _consumerStopped;
    private readonly HashSet<(Guid RunId, Guid BuildId)> _reportedAfterConsumerStopped = [];

    private Channel<TraceLogQueueItem>? _channel;
    private Task? _consumerTask;
    private string _sessionDirectory = string.Empty;
    private bool _acceptingWrites;
    private bool _started;
    private bool _disposed;

    /// <summary>Capacity of the bounded queue that keeps the tick thread from blocking. A buffer that can absorb several seconds of 10Hz × hundreds of hits/tick (internal set for replacement in tests).</summary>
    internal int QueueCapacity { get; set; } = 8192;

    /// <summary>Guideline for the number of characters in one chunk. Once exceeded, writing goes to a new chunk from the next tick (the rows of one tick are never split, so it is not a strict limit; internal set for replacement in tests).</summary>
    internal int ChunkSizeCapChars { get; set; } = 5_000_000;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ValidateOptions();

        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException("Trace log session writer is already started.");
            }

            _started = true;
        }

        var rtdRoot = RtdRootState.Resolve(options);
        if (!rtdRoot.IsAvailable)
        {
            return Task.CompletedTask;
        }

        _sessionDirectory = SessionFileLayout.BuildSessionDirectory(rtdRoot.DirectoryPath!);

        // SPSC with one writer (the tick thread) and one reader (the consumer). When full, TryWrite returns false, and the item is dropped + counted.
        var channel = Channel.CreateBounded<TraceLogQueueItem>(new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        _channel = channel;
        _consumerTask = ConsumeAsync(channel.Reader);

        lock (_lifecycleGate)
        {
            _acceptingWrites = true;
        }

        _log.LogInformation("Trace log session output started: {SessionDirectory}", _sessionDirectory);
        return Task.CompletedTask;
    }

    private void ValidateOptions()
    {
        if (options.SessionTraceLogChunkTicks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DebuggerHostOptions.SessionTraceLogChunkTicks),
                options.SessionTraceLogChunkTicks,
                "Trace log chunk size (ticks) must be positive.");
        }

        if (options.SessionTraceLogRetainedChunks <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DebuggerHostOptions.SessionTraceLogRetainedChunks),
                options.SessionTraceLogRetainedChunks,
                "Trace log retained chunk count must be positive.");
        }
    }

    public void OnObservationTick(ObservationTickUpdate observationTickUpdate)
    {
        Channel<TraceLogQueueItem>? channel;
        lock (_lifecycleGate)
        {
            if (!_acceptingWrites)
            {
                return;
            }

            channel = _channel;
        }

        if (channel == null)
        {
            return;
        }

        if (!_consumerStopped)
        {
            try
            {
                Enqueue(observationTickUpdate, channel);
            }
            catch (Exception ex)
            {
                // Left without queuing part of this tick. What was queued is unknown, so leave it as a loss of one tick per project the tick carried.
                foreach (var activity in observationTickUpdate.EnumerateProjectActivities())
                {
                    if (_projectsByBuild.TryGetValue((observationTickUpdate.RunId, activity.BuildId), out var project))
                    {
                        ReportLost(project, LostOrigin.Writer, LostReason.TickCallbackFailed, observationTickUpdate.TickSeq, observationTickUpdate.TickSeq, count: 1);
                    }
                }
                _log.LogWarning(ex, "Failed to enqueue observation tick for trace log: RunId={RunId}, TickSeq={TickSeq}", observationTickUpdate.RunId, observationTickUpdate.TickSeq);
            }
        }

        // Look after queuing: what was queued before the writer stops is taken over and made into marks when the writer stops.
        if (_consumerStopped)
        {
            ReportTickAfterConsumerStopped(observationTickUpdate);
        }
    }

    private void ReportTickAfterConsumerStopped(ObservationTickUpdate observationTickUpdate)
    {
        foreach (var activity in observationTickUpdate.EnumerateProjectActivities())
        {
            var buildKey = (observationTickUpdate.RunId, activity.BuildId);
            if (_excludedRunBuilds.Contains(buildKey) || !_reportedAfterConsumerStopped.Add(buildKey))
            {
                continue;
            }

            sessionOutputGapReporter?.ReportNotWrittenToSession(
                observationTickUpdate.RunId, activity.BuildId, activity.InstrumentationMap.ProjectName, ConsumerStoppedDetail);
        }
    }

    private void Enqueue(ObservationTickUpdate observationTickUpdate, Channel<TraceLogQueueItem> channel)
    {
        var runId = observationTickUpdate.RunId;
        var runDirectoryName = SessionFileLayout.BuildRunDirectoryName(observationTickUpdate.RunStartedAt, runId);
        foreach (var activity in observationTickUpdate.EnumerateProjectActivities())
        {
            TrackProject(activity, runId, runDirectoryName, observationTickUpdate.ProcessId);
        }

        // The current set is a state: make one row only for projects where it was switched (queued before the trace events of the tick). Never dropped, like held (if dropped, later hits would be read as under the previous set).
        // The first one learned is not a switch, so it does not become a row and is written in the meta of the chunk opened next.
        foreach (var activity in observationTickUpdate.EnumerateProjectActivities())
        {
            var buildKey = (runId, activity.BuildId);
            if (activity.CurrentSet is not { } currentSet
                || ((_lastSetIdByBuild.TryGetValue(buildKey, out var lastSetId) ? lastSetId : null) is var previousSetId && previousSetId == currentSet.SetId))
            {
                continue;
            }

            _lastSetIdByBuild[buildKey] = currentSet.SetId;
            if (!TryGetProject(runId, activity.BuildId, "Current set", out var project))
            {
                continue;
            }

            var item = new TraceLogQueueItem(project, observationTickUpdate.TickSeq, observationTickUpdate.Timestamp, Event: null, Held: null, CurrentSet: currentSet, IsInitialCurrentSet: previousSetId == null);
            if (!channel.Writer.TryWrite(item))
            {
                _overflowHeld.Enqueue(item);
            }
        }

        // Nodes are not queued: when a trace event is written, its parents are followed in the table of the run and written to the node file (many nodes never push out trace events).
        var executionNodes = observationTickUpdate.ExecutionNodes;
        foreach (var traceEvent in observationTickUpdate.Events)
        {
            // A trace event of a project for which no activity has arrived by this tick (normally does not happen). Discard it, because the destination cannot be determined.
            if (!TryGetProject(runId, traceEvent.BuildId, "Trace event", out var project))
            {
                continue;
            }

            if (!channel.Writer.TryWrite(new TraceLogQueueItem(project, observationTickUpdate.TickSeq, observationTickUpdate.Timestamp, traceEvent, Held: null, executionNodes)))
            {
                ReportLost(project, observationTickUpdate.TickSeq);
            }
        }

        // held is a state: only for projects where it changed from the list queued before, make the whole list at that time into one row (written also when it became empty).
        foreach (var activity in observationTickUpdate.EnumerateProjectActivities())
        {
            var buildKey = (runId, activity.BuildId);
            var held = activity.Held;
            var previous = _lastHeldByBuild.TryGetValue(buildKey, out var last) ? last : null;
            if (previous == null ? held.Count == 0 : HeldEquality.AreSame(previous, held))
            {
                continue;
            }

            _lastHeldByBuild[buildKey] = held;
            if (!TryGetProject(runId, activity.BuildId, "Held", out var project))
            {
                continue;
            }

            var item = new TraceLogQueueItem(project, observationTickUpdate.TickSeq, observationTickUpdate.Timestamp, Event: null, held, executionNodes);
            if (!channel.Writer.TryWrite(item))
            {
                _overflowHeld.Enqueue(item);
            }
        }

        foreach (var loss in observationTickUpdate.Losses)
        {
            if (!TryGetProject(runId, loss.BuildId, "Observation loss", out var project))
            {
                continue;
            }

            // Losses carried on a tick (windows the debuggee closed, ticks the debugger's tick processing discarded) are received as whole windows without recounting, unlike losses on the writer side.
            ReportLost(
                project,
                TraceLogJsonlFormatter.ToLostOrigin(loss.Origin),
                TraceLogJsonlFormatter.LostReasonOf(loss),
                loss.FromTickSeq,
                loss.ToTickSeq,
                loss.Count,
                TraceLogJsonlFormatter.LostKindOf(loss),
                loss.FirstSeq);
        }
    }

    // Whether the destination of the project is known. Records of an unknown build (no activity has arrived, or its destination was excluded) are discarded, with a warning only once per build.
    private bool TryGetProject(Guid runId, Guid buildId, string what, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ProjectWriterRef? project)
    {
        if (_projectsByBuild.TryGetValue((runId, buildId), out project))
        {
            return true;
        }

        if (_warnedUnknownBuilds.Add((runId, buildId)))
        {
            _log.LogWarning("{What} for unknown project is excluded from session output: RunId={RunId}, BuildId={BuildId}", what, runId, buildId);
        }

        return false;
    }

    private void TrackProject(ObservationTickProjectActivity activity, Guid runId, string runDirectoryName, int? processId)
    {
        var buildKey = (runId, activity.BuildId);
        if (_projectsByBuild.ContainsKey(buildKey) || _excludedRunBuilds.Contains(buildKey))
        {
            return;
        }

        // Assemble the destination only once per run × build (no normalization per tick). Projects without a key are also written, under `_unkeyed`.
        var projectStableKey = activity.InstrumentationMap.ProjectStableKey;
        if (!SessionFileLayout.TryBuildRunProjectRelativePath(projectStableKey, activity.BuildId, out var relativePath)
            || !SessionFileLayout.TryResolveRunProjectDirectory(_sessionDirectory, runDirectoryName, relativePath, out var projectDirectory))
        {
            // The key points outside. Registration validates the Map, so this is normally not reached (a second line of defense). Never write outside the session.
            // Hits of this build are discarded as "unknown project" (without repeating that warning). The record on the screen has them, so make it a mark on the run for readers of the file.
            _excludedRunBuilds.Add(buildKey);
            _warnedUnknownBuilds.Add(buildKey);
            sessionOutputGapReporter?.ReportNotWrittenToSession(
                runId, activity.BuildId, activity.InstrumentationMap.ProjectName,
                "The project's ProjectStableKey does not resolve inside the session directory, so its trace log is not written.");
            return;
        }

        // The writer information of a run × build is immutable for the lifetime of the process (the Map and process of the same build do not change within a run).
        _projectsByBuild[buildKey] = new ProjectWriterRef(
            projectStableKey.Length == 0 ? null : projectStableKey,
            runId,
            projectDirectory,
            Path.Combine(_sessionDirectory, SessionFileLayout.BuildRunExecutionNodesRelativePath(runDirectoryName)),
            processId,
            activity.BuildId,
            activity.Timestamp,
            activity.InstrumentationMap);
    }

    /// <summary>Adds one item discarded on the writer side to a window (the place and reason of the loss are fixed at the call site).</summary>
    [Governance.LeavesMark]
    private void ReportLost(ProjectWriterRef project, ulong tickSeq)
        => ReportLost(project, LostOrigin.Writer, LostReason.QueueOverflow, tickSeq, tickSeq, count: 1);

    [Governance.MarkSink]
    private void ReportLost(
        ProjectWriterRef project,
        LostOrigin origin,
        LostReason reason,
        ulong fromTick,
        ulong toTick,
        long count,
        LostKind? kind = null,
        ulong? firstSeq = null)
    {
        lock (_lostGate)
        {
            // Counting across runs would attribute everything to the run that first made the window. Separate windows per run, and output to the chunks of its own run.
            // The first discarded number is where the sequence of the tick breaks, so windows with different numbers are never folded (folding would lose the ability to say "nothing from here on").
            var lostKey = (project.RunId, project.BuildId, origin, reason, kind, firstSeq);
            if (_pendingLost.TryGetValue(lostKey, out var window))
            {
                window.Count += count;
                window.FromTick = Math.Min(window.FromTick, fromTick);
                window.ToTick = Math.Max(window.ToTick, toTick);
            }
            else
            {
                _pendingLost[lostKey] = new LostWindow(project, origin, reason, kind, fromTick, toTick, count, firstSeq);
            }
        }
    }

    private async Task ConsumeAsync(ChannelReader<TraceLogQueueItem> reader)
    {
        var batch = new List<TraceLogQueueItem>(MaxBatchSize);
        try
        {
            while (await reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (batch.Count < MaxBatchSize && reader.TryRead(out var item))
                {
                    batch.Add(item);
                }

                await ProcessBatchAsync(batch).ConfigureAwait(false);

                // A batch already written is not counted as unwritten when the loop stops.
                batch.Clear();
            }

            // Channel completed = the final stage of the stop drain. Finish only after writing all unreported losses.
            // What failed to be appended in the final batch returns to the windows as losses, so try writing exactly once more (with IO that keeps failing, do not pursue further).
            await ProcessBatchAsync([]).ConfigureAwait(false);
            if (HasPendingLost())
            {
                await ProcessBatchAsync([]).ConfigureAwait(false);
            }

            await FlushExecutionNodeFilesAsync().ConfigureAwait(false);
            ReportUnwrittenLostWindows();
        }
        catch (Exception ex)
        {
            // When the loop stops, trace-log is not written from then on (observation and the record on the screen continue). Leave the marks first, so that readers of the file do not believe "absent".
            ReportConsumerStopped(reader, batch);
            _log.LogError(ex, "Trace log session consumer loop failed");
        }
    }

    private const string ConsumerStoppedDetail =
        "The trace log writer stopped after an unexpected failure; observations from here on are not written to the trace log.";

    /// <summary>
    /// The writer loop stopped. Makes the projects of what was left unwritten (this batch, the rows left in the queue, the loss windows) marks on the run.
    /// Later ticks are not queued; the tick thread makes a mark per project (<see cref="ReportTickAfterConsumerStopped"/>).
    /// </summary>
    [Governance.LeavesMark]
    private void ReportConsumerStopped(ChannelReader<TraceLogQueueItem> reader, IReadOnlyList<TraceLogQueueItem> failedBatch)
    {
        _consumerStopped = true;

        var unwritten = new Dictionary<(Guid RunId, Guid BuildId), ProjectWriterRef>();
        void Add(ProjectWriterRef project) => unwritten.TryAdd((project.RunId, project.BuildId), project);

        foreach (var item in failedBatch)
        {
            Add(item.Project);
        }

        while (reader.TryRead(out var item))
        {
            Add(item.Project);
        }

        while (_overflowHeld.TryDequeue(out var item))
        {
            Add(item.Project);
        }

        lock (_lostGate)
        {
            foreach (var lost in _pendingLost.Values)
            {
                Add(lost.Project);
            }

            _pendingLost.Clear();
        }

        ReportExecutionNodeFilesStopped();
        foreach (var project in unwritten.Values)
        {
            sessionOutputGapReporter?.ReportNotWrittenToSession(project.RunId, project.BuildId, project.Map.ProjectName, ConsumerStoppedDetail);
        }
    }

    /// <summary>Loss windows that could not be written by the end of the stop do not remain in the trace-log. Makes them marks on the run, so that readers of the file do not read it as "no loss".</summary>
    private void ReportUnwrittenLostWindows()
    {
        List<LostWindow> unwritten;
        lock (_lostGate)
        {
            unwritten = [.. _pendingLost.Values];
            _pendingLost.Clear();
        }

        foreach (var lost in unwritten)
        {
            sessionOutputGapReporter?.ReportNotWrittenToSession(
                lost.Project.RunId, lost.Project.BuildId, lost.Project.Map.ProjectName,
                $"A lost record ({ExternalVocabulary.NameOf(lost.Reason)}, ticks {lost.FromTick}-{lost.ToTick}) could not be written to the trace log before the debugger stopped.");
        }
    }

    private bool HasPendingLost()
    {
        lock (_lostGate)
        {
            return _pendingLost.Count > 0;
        }
    }

    private async Task ProcessBatchAsync(IReadOnlyList<TraceLogQueueItem> batch)
    {
        var buffers = new List<ChunkBuffer>();

        // Write losses before the hits of this batch, to roughly keep the order of occurrence.
        // Each window has the ProjectWriterRef of its own run × project, so it goes to the chunk of its own run regardless of the enumeration order.
        List<LostWindow> lostWindows;
        lock (_lostGate)
        {
            if (_pendingLost.Count == 0)
            {
                lostWindows = [];
            }
            else
            {
                lostWindows = [.. _pendingLost.Values];
                _pendingLost.Clear();
            }
        }

        var taken = new List<TraceLogQueueItem>(batch.Count);
        try
        {
            foreach (var lost in lostWindows)
            {
                var state = ResolveChunkState(lost.Project);
                await EnsureChunkAsync(state, lost.Project, lost.FromTick, at: null, buffers).ConfigureAwait(false);
                var buffer = AppendLine(state, buffers, TraceLogJsonlFormatter.FormatLost(lost.Origin, lost.Reason, lost.FromTick, lost.ToTick, lost.Count, kind: lost.Kind, firstSeq: lost.FirstSeq));
                buffer.LostWindows.Add(lost);
            }

            // First bring back the held rows set aside because the queue was full (the rows have the tick, so readers can restore the time series even if the order relative to trace events is swapped).
            while (_overflowHeld.TryDequeue(out var overflowHeld))
            {
                taken.Add(overflowHeld);
                await ProcessItemAsync(overflowHeld, buffers).ConfigureAwait(false);
            }

            foreach (var item in batch)
            {
                taken.Add(item);
                await ProcessItemAsync(item, buffers).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // An unexpected failure while assembling rows. Never stop the loop (stopping would cut off all later trace-log); this is before the append, so nothing has been written.
            // Return the loss windows taken over as windows, and count the trace events and held of this batch as `writerFailed` with their count and tick range per project.
            foreach (var lost in lostWindows)
            {
                ReportLost(lost.Project, lost.Origin, lost.Reason, lost.FromTick, lost.ToTick, lost.Count, lost.Kind, lost.FirstSeq);
            }

            ReportBatchFailed(taken);
            _log.LogError(ex, "Failed to build trace log lines for a batch; the batch is recorded as lost");
            return;
        }

        foreach (var buffer in buffers)
        {
            try
            {
                // Never cancel the append, so that the drain at stop writes everything.
                await fileWriter.AppendFileAsync(buffer.Path, buffer.Content.ToString(), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Never stop the loop because of an append failure. Rows that could not be written are never lost silently; they are written as losses in the next batch.
                ReportAppendFailed(buffer);
                _log.LogWarning(ex, "Failed to append trace log chunk: {ChunkPath}", buffer.Path);
            }
        }
    }

    [Governance.LeavesMark]
    private void ReportBatchFailed(IReadOnlyList<TraceLogQueueItem> items)
    {
        foreach (var group in items.GroupBy(item => (item.Project.RunId, item.Project.BuildId)))
        {
            var project = group.First().Project;
            ReportLost(project, LostOrigin.Writer, LostReason.WriterFailed, group.Min(item => item.Tick), group.Max(item => item.Tick), group.Count());
        }
    }

    /// <summary>
    /// Turns the content of a buffer that could not be appended back into losses: returns the windows of the lost rows it carried as windows, and counts the hit and wait rows as `appendFailed` with their count and tick range.
    /// If it carried a meta row, the meta is rewritten before the next row written to that chunk (never makes a chunk without a meta).
    /// </summary>
    [Governance.LeavesMark]
    private void ReportAppendFailed(ChunkBuffer buffer)
    {
        foreach (var lost in buffer.LostWindows)
        {
            ReportLost(lost.Project, lost.Origin, lost.Reason, lost.FromTick, lost.ToTick, lost.Count, lost.Kind, lost.FirstSeq);
        }

        if (buffer.ExecutionNodeFile is { } executionNodeFile)
        {
            executionNodeFile.OnAppendFailed(buffer);
            return;
        }

        if (buffer.Project is not { } project)
        {
            return;
        }

        if (buffer.ItemCount > 0)
        {
            ReportLost(project, LostOrigin.Writer, LostReason.AppendFailed, buffer.ItemFromTick, buffer.ItemToTick, buffer.ItemCount);
        }

        var state = ResolveChunkState(project);
        if (buffer.HasMeta && state.CurrentChunkPath == buffer.Path)
        {
            state.RewriteMetaBeforeNextLine();
        }
    }

    private async Task ProcessItemAsync(TraceLogQueueItem item, List<ChunkBuffer> buffers)
    {
        var state = ResolveChunkState(item.Project);
        if (item is { IsInitialCurrentSet: true, CurrentSet: { } initialSet })
        {
            // The first current set learned is not a switch. Make neither a row nor a chunk; write it in the meta of the chunk opened next
            state.CurrentSet = initialSet;
            return;
        }

        await EnsureChunkAsync(state, item.Project, item.Tick, item.TickAt, buffers).ConfigureAwait(false);

        if (item.CurrentSet is { } currentSet)
        {
            // The meta of chunks opened after this row states this set.
            AppendLine(state, buffers, TraceLogJsonlFormatter.FormatCurrentSet(item.Tick, item.TickAt, currentSet)).AddItem(item.Project, item.Tick);
            state.CurrentSet = currentSet;
            return;
        }

        if (item.Held is { } held)
        {
            AppendLine(state, buffers, TraceLogJsonlFormatter.FormatHeld(item.Tick, item.TickAt, held)).AddItem(item.Project, item.Tick);
            foreach (var thread in held.Values.SelectMany(statement => statement.Threads))
            {
                await AppendExecutionNodesOfAsync(item, thread.ExecutionNodeId, buffers).ConfigureAwait(false);
            }

            return;
        }

        // Count only trace event rows (hit, wait start, wait end) toward the chunk size (state rows and lost are few).
        var traceEvent = item.Event!;
        var line = TraceLogJsonlFormatter.FormatEvent(item.Project.Map, item.Tick, traceEvent);
        state.Budget.Take(line.Length, item.Tick);
        AppendLine(state, buffers, line).AddItem(item.Project, item.Tick);

        // Write the node of the written row, together with its ancestors, to the node file.
        await AppendExecutionNodesOfAsync(item, traceEvent.ExecutionNodeId, buffers).ConfigureAwait(false);
    }

    private Task AppendExecutionNodesOfAsync(TraceLogQueueItem item, long nodeId, List<ChunkBuffer> buffers)
        => nodeId > 0 && item.ExecutionNodes is { } executionNodes
            ? AppendExecutionNodesAsync(item.Project, executionNodes, nodeId, item.Tick, item.TickAt, buffers)
            : Task.CompletedTask;

    /// <summary>Gets the chunk state of a run × build (creates it if absent). The writer does not change within a run, so there is no path for reset or disposal.</summary>
    private ProjectChunkState ResolveChunkState(ProjectWriterRef project)
    {
        if (!_chunkStates.TryGetValue((project.RunId, project.BuildId), out var state))
        {
            state = new ProjectChunkState(project);
            _chunkStates[(project.RunId, project.BuildId)] = state;
        }

        return state;
    }

    private async Task EnsureChunkAsync(
        ProjectChunkState state,
        ProjectWriterRef project,
        ulong tick,
        DateTimeOffset? at,
        List<ChunkBuffer> buffers)
    {
        if (at is { } tickAt)
        {
            state.LastTickAt = tickAt;
        }

        if (state.NextChunkFor(tick, (ulong)options.SessionTraceLogChunkTicks, ChunkSizeCapChars) is not { } next)
        {
            return;
        }

        var chunkPath = Path.Combine(
            project.ProjectDirectory,
            SessionFileLayout.TraceLogDirectoryName,
            SessionFileLayout.BuildTraceLogChunkFileName(next.StartTick, next.EndTick));

        var metaLine = TraceLogJsonlFormatter.FormatChunkMeta(
            project.Key, project.RunId, project.BuildId, project.ProcessId, next.StartTick, next.EndTick, project.FirstTickAt, state.CurrentSet);

        // A chunk opened by a loss row has no time, so use the time of the last tick seen in this project (used only to estimate how far back one can go).
        state.OpenChunk(next, chunkPath, metaLine, state.LastTickAt ?? project.FirstTickAt);
        var metaBuffer = AppendLineTo(buffers, chunkPath, metaLine);
        metaBuffer.HasMeta = true;
        metaBuffer.Project = project;
        await RotateChunksAsync(state, buffers).ConfigureAwait(false);
        ReportSessionFiles(state);
    }

    /// <summary>Tells the project the range one can go back in the files (the read port of `Observation Usage` reads it). Changes only when a chunk is opened.</summary>
    private void ReportSessionFiles(ProjectChunkState state)
    {
        if (processRepository?.FindRunIncludingDisconnected(state.Project.RunId)?.GetProject(state.Project.BuildId) is not { } project)
        {
            return;
        }

        SeekBackShortenedBy? shortenedBy = !state.HasRotated
            ? SeekBackShortenedBy.NotYetFull
            : state.WrittenChunks.Any(chunk => chunk.CutBySize) ? SeekBackShortenedBy.FileSize : null;
        project.ReportSessionFiles(new SessionFileRange(
            state.WrittenChunks[0].OpenedAt,
            (long)options.SessionTraceLogRetainedChunks * options.SessionTraceLogChunkTicks,
            shortenedBy));
    }

    // Deletes from the oldest chunk beyond the retained count (a limit on the amount an AI can read; guaranteeing going back is the responsibility of the Flight Recorder).
    private async Task RotateChunksAsync(ChunkCursor state, List<ChunkBuffer> buffers)
    {
        ulong? deletedThroughTick = null;
        while (state.WrittenChunks.Count > options.SessionTraceLogRetainedChunks)
        {
            var oldest = state.WrittenChunks[0];
            deletedThroughTick = oldest.EndTick;
            state.RemoveOldestChunk();
            buffers.RemoveAll(buffer => buffer.Path == oldest.Path);
            try
            {
                await fileWriter.DeleteFileAsync(oldest.Path, CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable RTD1801 // Only an old chunk cannot be deleted; no facts are discarded (more than needed remains)
            catch (Exception ex)
#pragma warning restore RTD1801
            {
                _log.LogWarning(ex, "Failed to rotate trace log chunk: {ChunkPath}", oldest.Path);
            }
        }

        // The oldest remaining chunk has the deletion boundary (no index file is made; the row has its own tick, so the end of the file is fine).
        // When that chunk is deleted, write to the next oldest. Even if a write fails, it is rewritten at the next rotation (per chunk from then on).
        if (deletedThroughTick is { } throughTick)
        {
            AppendLineTo(buffers, state.WrittenChunks[0].Path, TraceLogJsonlFormatter.FormatRotated(throughTick));
        }
    }

    // Rows that count toward the chunk size (trace events, nodes) are counted with ChunkBudget.Take before calling this. meta, lost, and state rows are not counted.
    private static ChunkBuffer AppendLine(ChunkCursor state, List<ChunkBuffer> buffers, string line)
    {
        // For a chunk whose meta could not be written in the previous batch, rewrite the meta before the next row.
        if (state.TakeMetaToRewrite() is { } metaLine)
        {
            AppendLineTo(buffers, state.CurrentChunkPath!, metaLine).HasMeta = true;
        }

        return AppendLineTo(buffers, state.CurrentChunkPath!, line);
    }

    private static ChunkBuffer AppendLineTo(List<ChunkBuffer> buffers, string path, string line)
    {
        foreach (var buffer in buffers)
        {
            if (buffer.Path == path)
            {
                buffer.Content.Append(line);
                return buffer;
            }
        }

        var created = new ChunkBuffer(path);
        created.Content.Append(line);
        buffers.Add(created);
        return created;
    }

    public async ValueTask DisposeAsync()
    {
        await _disposeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            lock (_lifecycleGate)
            {
                // Close the entrance first. Later ticks cannot enqueue.
                _acceptingWrites = false;
            }

            _channel?.Writer.TryComplete();
            if (_consumerTask != null)
            {
                // The consumer completes only after writing everything left in the queue and the loss records (drain).
                await _consumerTask.ConfigureAwait(false);
            }

            lock (_lifecycleGate)
            {
                _disposed = true;
            }
        }
        finally
        {
            _disposeGate.Release();
        }
    }

    /// <summary>Writer information of a run × build (immutable for the lifetime of the process). Used to match queue items with the consumer state.</summary>
    /// <param name="Key">Name (`project` of the meta). null for a project without a key, and the field of the meta is omitted.</param>
    /// <param name="ProjectDirectory">Absolute path of the project folder, confirmed to stay under the session.</param>
    /// <param name="ExecutionNodesDirectory">Folder of the node files of this run (directly under the run).</param>
    private sealed record ProjectWriterRef(
        string? Key,
        Guid RunId,
        string ProjectDirectory,
        string ExecutionNodesDirectory,
        int? ProcessId,
        Guid BuildId,
        DateTimeOffset FirstTickAt,
        ProjectInstrumentationMap Map);

    /// <summary>Event, Held, and CurrentSet are mutually exclusive (only one of them has a value). IsInitialCurrentSet is the first current set learned (does not become a row). TickAt is the real time of the tick it belongs to (carried by held rows; trace events have their own At).</summary>
    /// <param name="ExecutionNodes">Execution Node table of the run (used to look up nodes together with their parents when writing rows).</param>
    private readonly record struct TraceLogQueueItem(
        ProjectWriterRef Project,
        ulong Tick,
        DateTimeOffset TickAt,
        TraceEventEntry? Event,
        IReadOnlyDictionary<int, HeldStatement>? Held,
        ExecutionNodeTable? ExecutionNodes = null,
        ObservationSetRef? CurrentSet = null,
        bool IsInitialCurrentSet = false);

    /// <summary>Number of characters of the rows written to one chunk that count toward the size (trace events in project chunks, nodes in node chunks), and their last tick.</summary>
    private sealed class ChunkBudget
    {
        private long _chars;
        private ulong _lastTick;

        public void Take(int lineChars, ulong tick)
        {
            _chars += lineChars;
            _lastTick = Math.Max(_lastTick, tick);
        }

        /// <summary>Whether to write to a new chunk from the rows of this tick. The rows of one tick are never split, so rows of the tick that exceeded the guideline and of earlier ticks are written to the current chunk.</summary>
        public bool IsFullBefore(ulong tick, int capChars) => _chars > capChars && tick > _lastTick;

        /// <param name="startTick">Start tick in the name of the chunk. Cuts only at ticks after this, so that a chunk of the same name is never opened twice.</param>
        public void StartChunk(ulong startTick) => (_chars, _lastTick) = (0, startTick);
    }

    /// <summary>The chunk to open next.</summary>
    /// <param name="Index">Number of the tick grid.</param>
    /// <param name="StartTick">Start tick in the name and meta (the start of the grid, or the tick of the cut by size).</param>
    /// <param name="EndTick">Tick of the end of the grid.</param>
    /// <param name="BySize">Cut in the middle of the grid because the previous chunk exceeded the size guideline.</param>
    private readonly record struct ChunkStart(ulong Index, ulong StartTick, ulong EndTick, bool BySize);

    /// <summary>A chunk written and not yet deleted.</summary>
    /// <param name="EndTick">Last tick to write to this chunk (if cut by size, the one before the start of the next chunk).</param>
    /// <param name="OpenedAt">Time when writing started (used to estimate how far back one can go).</param>
    /// <param name="CutBySize">Cut by size (shorter than one grid).</param>
    private readonly record struct WrittenChunk(string Path, ulong EndTick, DateTimeOffset OpenedAt, bool CutBySize);

    /// <summary>Unit of aggregating and recording losses. There is one window per attribution (Run × Build) and place, reason, and kind of discarding, and it becomes one lost row.</summary>
    private sealed class LostWindow(
        ProjectWriterRef project,
        LostOrigin origin,
        LostReason reason,
        LostKind? kind,
        ulong fromTick,
        ulong toTick,
        long count,
        ulong? firstSeq = null)
    {
        public ProjectWriterRef Project { get; } = project;
        public LostOrigin Origin { get; } = origin;
        public LostReason Reason { get; } = reason;
        public LostKind? Kind { get; } = kind;
        public ulong FromTick { get; set; } = fromTick;
        public ulong ToTick { get; set; } = toTick;
        public long Count { get; set; } = count;
        public ulong? FirstSeq { get; } = firstSeq;
    }

    /// <summary>Rows to append to one chunk in one batch, and a note of the content for turning it back into losses when the append fails.</summary>
    private sealed class ChunkBuffer(string path)
    {
        public string Path { get; } = path;
        public StringBuilder Content { get; } = new();

        /// <summary>Windows of the lost rows carried (returned as windows on failure).</summary>
        public List<LostWindow> LostWindows { get; } = [];

        public ProjectWriterRef? Project { get; set; }

        /// <summary>If this is a buffer of a node file, the node file of the run (returned as node losses on failure).</summary>
        public ExecutionNodeFileState? ExecutionNodeFile { get; set; }

        /// <summary>lost rows of the node file carried (returned as rows on failure).</summary>
        public List<string> ExecutionNodeLostLines { get; } = [];

        public bool HasMeta { get; set; }
        public long ItemCount { get; private set; }
        public ulong ItemFromTick { get; private set; } = ulong.MaxValue;
        public ulong ItemToTick { get; private set; }

        /// <summary>One hit or wait row was added (on failure, counted as `appendFailed` with the count and tick range).</summary>
        public void AddItem(ProjectWriterRef project, ulong tick)
        {
            Project = project;
            CountItem(tick);
        }

        /// <summary>One node row was added (tick is the tick of the hit that pointed to the node).</summary>
        public void AddExecutionNode(ExecutionNodeFileState file, ulong tick)
        {
            ExecutionNodeFile = file;
            CountItem(tick);
        }

        private void CountItem(ulong tick)
        {
            ItemCount++;
            ItemFromTick = Math.Min(ItemFromTick, tick);
            ItemToTick = Math.Max(ItemToTick, tick);
        }
    }

    private sealed class ProjectChunkState(ProjectWriterRef project) : ChunkCursor
    {
        public ProjectWriterRef Project { get; } = project;

        /// <summary>Set of the last currentSet row written (written in the meta of the chunk opened next).</summary>
        public ObservationSetRef? CurrentSet { get; set; }

        /// <summary>Time of the tick that the rows of this project last had.</summary>
        public DateTimeOffset? LastTickAt { get; set; }
    }

    /// <summary>Current position in a sequence of chunks cut by tick range and size (the trace-log of a project and the node files of a run are cut in the same way).</summary>
    private abstract class ChunkCursor
    {
        private readonly List<WrittenChunk> _writtenChunks = [];
        private ulong? _currentChunkIndex;
        private string? _metaLine;
        private bool _rewriteMeta;

        public string? CurrentChunkPath { get; private set; }
        public IReadOnlyList<WrittenChunk> WrittenChunks => _writtenChunks;
        public ChunkBudget Budget { get; } = new();

        /// <summary>Old chunks have been deleted because the retained count was exceeded.</summary>
        public bool HasRotated { get; private set; }

        /// <summary>The chunk to open, if a new one is opened before writing the rows of this tick. null to write to the current chunk.</summary>
        /// <remarks>
        /// Chunks only ever move forward. Rows of earlier ticks (the start of a loss window, a wait that came back late) are written to the current chunk (the rows have their own tick).
        /// Reopening a previous chunk would duplicate the meta, and the retained list would swell with duplicates and delete chunks that should still be retained.
        /// </remarks>
        public ChunkStart? NextChunkFor(ulong tick, ulong chunkTicks, int sizeCapChars)
        {
            var index = tick / chunkTicks;
            var endTick = ((index + 1) * chunkTicks) - 1;
            if (_currentChunkIndex is not { } current || index > current)
            {
                return new ChunkStart(index, index * chunkTicks, endTick, BySize: false);
            }

            return index == current && Budget.IsFullBefore(tick, sizeCapChars) ? new ChunkStart(index, tick, endTick, BySize: true) : null;
        }

        public virtual void OpenChunk(ChunkStart start, string chunkPath, string metaLine, DateTimeOffset openedAt)
        {
            if (start.BySize)
            {
                // The previous chunk was closed without writing to the end of the grid. Match the boundary stated on deletion (rotated) to the written range.
                _writtenChunks[^1] = _writtenChunks[^1] with { EndTick = start.StartTick - 1, CutBySize = true };
            }

            _currentChunkIndex = start.Index;
            CurrentChunkPath = chunkPath;
            Budget.StartChunk(start.StartTick);
            _writtenChunks.Add(new WrittenChunk(chunkPath, start.EndTick, openedAt, start.BySize));
            _metaLine = metaLine;
            _rewriteMeta = false;
        }

        public void RemoveOldestChunk()
        {
            _writtenChunks.RemoveAt(0);
            HasRotated = true;
        }

        /// <summary>The meta of the current chunk could not be written. It is rewritten before the next row written to this chunk.</summary>
        public void RewriteMetaBeforeNextLine() => _rewriteMeta = true;

        public string? TakeMetaToRewrite()
        {
            if (!_rewriteMeta)
            {
                return null;
            }

            _rewriteMeta = false;
            return _metaLine;
        }
    }
}
