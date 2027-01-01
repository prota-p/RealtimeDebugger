using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.ExecutionNodes;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using RealtimeDebugger.Protocol.InstrumentationMap;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using DomainCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Runtime state of one project in the debuggee. There are several, one per project, looked up through ProjectRuntimeRepository. The internal parts (Buffer / Registry / Cache) are private.</summary>
[DomainRole(DomainRole.AggregateRoot)]
internal sealed class ProjectRuntimeState
{
    public Guid BuildId { get; }

    public string ProjectName { get; }

    public ProjectInstrumentationMap ProjectInstrumentationMap { get; }

    /// <summary>Bytes embedded in the DLL (the Map and the source), passed to the debugger on every registration.</summary>
    public EmbeddedBuild EmbeddedBuild { get; }

    private readonly ExecutionActivityBuffer _executionActivityBuffer;

    private readonly TracepointRegistry _tracepointRegistry;

    /// <summary>Marks for the entries of methods that have a Tracepoint or WaitPoint. Read by the entry of every method (the wrapper), so the registered type (ProjectRuntimeInstanceBase) holds the reference directly.</summary>
    public ExecutionNodeEntryRegistry ExecutionNodeEntries { get; }

    private readonly LoopTable _loops;

    private readonly WaitPointRegistry _waitPointRegistry;

    private readonly WatchExpressionRegistry _watchExpressionRegistry;

    private readonly LatestTraceValueSnapshotCache _latestTraceValueSnapshotCache;

    private readonly StaticTypeTable _staticTypes;

    /// <param name="resolveStaticType">Static type number → type. Answered by the instrumented code itself (<c>ProjectRuntimeInstanceBase.GetStaticType</c>).</param>
    public ProjectRuntimeState(ProjectInstrumentationMap projectInstrumentationMap, EmbeddedBuild embeddedBuild, Func<int, Type?> resolveStaticType)
    {
        ProjectInstrumentationMap = projectInstrumentationMap ?? throw new ArgumentNullException(nameof(projectInstrumentationMap));
        EmbeddedBuild = embeddedBuild ?? throw new ArgumentNullException(nameof(embeddedBuild));
        BuildId = projectInstrumentationMap.BuildId;
        ProjectName = projectInstrumentationMap.ProjectName;
        _staticTypes = new StaticTypeTable(projectInstrumentationMap.StaticTypes, resolveStaticType);

        var statementCount = projectInstrumentationMap.StatementMappings.Count;
        _executionActivityBuffer = new ExecutionActivityBuffer(statementCount);
        _tracepointRegistry = new TracepointRegistry(statementCount);
        ExecutionNodeEntries = new ExecutionNodeEntryRegistry(projectInstrumentationMap.StatementMappings);
        _loops = new LoopTable(projectInstrumentationMap);
        _waitPointRegistry = new WaitPointRegistry(statementCount);
        _watchExpressionRegistry = new WatchExpressionRegistry(statementCount);
        _latestTraceValueSnapshotCache = new LatestTraceValueSnapshotCache(projectInstrumentationMap);
    }

    /// <summary>Marks the execution and checks whether the Tracepoint is enabled in a single call. Returns whether a Trace Value capture is needed.</summary>
    public bool RecordStatementExecution(int statementId)
    {
        if (!_executionActivityBuffer.MarkExecuted(statementId))
        {
            // A statement number outside the Map (an inconsistency between the rewriter and the Map). It cannot be marked, so count it as an internal inconsistency.
            RecordInternalLoss();
            return false;
        }

        return _tracepointRegistry.IsEnabled(statementId);
    }

    /// <summary>Sets only the execution mark. Used by the sending side so that the mark of the statement of a trace event carried in a tick (hit, wait start) is always carried in the same tick.</summary>
    /// <remarks>
    /// The executing side writes in the order mark → trace event, so if a tick collection falls between them, only the mark is carried in the previous tick. The statement of a trace event is known to have run, so setting it again does not change the facts.
    /// Numbers outside the Map are already counted as an internal inconsistency at the marking entry on the executing side, so they are not counted here.
    /// </remarks>
    public void MarkStatementExecuted(int statementId) => _executionActivityBuffer.MarkExecuted(statementId);

    // Number of observations discarded or truncated because of an internal inconsistency (collected every tick and sent as internal of Source Loss).
    private long _internalLossCount;

    /// <summary>Counts one observation as discarded or truncated because of an internal failure of RTD itself.</summary>
    // Reached only on an inconsistency. Not inlined, to keep the path of every statement execution (RecordStatementExecution) small.
    [MethodImpl(MethodImplOptions.NoInlining)]
    [Governance.MarkSink]
    public void RecordInternalLoss() => Interlocked.Increment(ref _internalLossCount);

    /// <summary>Returns the number of internal inconsistencies counted since the last collection, and resets it to 0.</summary>
    public long CollectInternalLossCount() => Interlocked.Exchange(ref _internalLossCount, 0);

    /// <summary>Applies a Tracepoint configuration snapshot and immediately clears the stale snapshots of statements whose enabled state changed.</summary>
    /// <param name="enabledBits">Tracepoints that are on.</param>
    /// <param name="localsNotRecordedBits">Tracepoints that do not record Locals. If omitted, all record them.</param>
    /// <remarks>Assumes serial processing on the receive loop (single-writer). A stale entry published late is eventually removed by <see cref="CleanupInvalidSnapshots"/> in housekeeping.</remarks>
    public void ApplyTracepointSnapshot(IReadOnlyList<int> enabledBits, IReadOnlyList<int>? localsNotRecordedBits = null)
    {
        // The order is node entries → enabling hits. In the reverse order, hits of calls that entered after the enabling took effect and before the entries did would come out without a node.
        ExecutionNodeEntries.ApplyTracepointSnapshot(enabledBits);
        var changedStatements = _tracepointRegistry.ApplySnapshot(enabledBits, localsNotRecordedBits ?? NoBits);
        foreach (var statementId in changedStatements)
        {
            ClearSnapshotIfInvalid(statementId);
        }
    }

    /// <summary>Applies a WaitPoint configuration snapshot by replacement. Empty entries mean clearing everything.</summary>
    /// <remarks>Assumes serial processing on the receive loop (single-writer). Opening the release gates is done by WaitPointGateController in Application; this only replaces the values for the wait decision.</remarks>
    public void ApplyWaitPointSnapshot(IReadOnlyList<WaitPointRuntimeEntry> entries)
    {
        _waitPointRegistry.ApplySnapshot(entries);
        ExecutionNodeEntries.ApplyWaitPointSnapshot(entries);
    }

    /// <summary>Returns the applied WaitPoint value of a statement. 0 = no WaitPoint, <see cref="System.Threading.Timeout.Infinite"/> = indefinite, positive = finite milliseconds.</summary>
    public int GetWaitPointMilliseconds(int statementId)
        => _waitPointRegistry.GetWaitMilliseconds(statementId);

    /// <summary>Cleans up, across all statements, snapshot entries that are disabled or whose activation epoch does not match (for low-frequency housekeeping).</summary>
    public void CleanupInvalidSnapshots()
    {
        var statementCount = ProjectInstrumentationMap.StatementMappings.Count;
        for (var statementId = 0; statementId < statementCount; statementId++)
        {
            ClearSnapshotIfInvalid(statementId);
        }
    }

    /// <summary>Reads the entry, checks that it is invalid (disabled / epoch mismatch), and then clears only that entry. A new entry published after the check is not cleared.</summary>
    private void ClearSnapshotIfInvalid(int statementId)
    {
        if (!_latestTraceValueSnapshotCache.TryGetEntry(statementId, out var entry))
        {
            return;
        }

        if (_tracepointRegistry.TryGetEnabledEpoch(statementId, out var currentEpoch)
            && currentEpoch == entry.TracepointActivationEpoch)
        {
            return;
        }

        _latestTraceValueSnapshotCache.ClearIfSame(statementId, entry);
    }

    /// <summary>Applies a Watch Expression configuration snapshot by replacement and returns the compilation accept/reject result for each entry. An empty snapshot means clearing everything.</summary>
    /// <remarks>Compilation is done on the control message processing side (single-writer), leaving only the execution of compiled evaluators on the TraceHit hot path.</remarks>
    public IReadOnlyList<DomainCompilationResult> ApplyWatchExpressionSnapshot(
        IReadOnlyList<WatchExpressionRequest> entries,
        TraceValueExpressionCompiler expressionCompiler,
        TraceValueInspectionService inspectionService)
    {
        var prepared = PrepareWatchExpressionSnapshot(entries, expressionCompiler, inspectionService);
        CommitWatchExpressionSnapshot(prepared);
        return prepared.Results;
    }

    /// <summary>Takes a Watch Expression configuration snapshot as far as compilation (not yet in effect). <see cref="CommitWatchExpressionSnapshot"/> swaps it in.</summary>
    /// <remarks>For one configuration message, the preparation of all projects is finished first, and then each project is swapped (time-consuming compilation is not inserted between the switches).</remarks>
    public PreparedWatchExpressionSnapshot PrepareWatchExpressionSnapshot(
        IReadOnlyList<WatchExpressionRequest> entries,
        TraceValueExpressionCompiler expressionCompiler,
        TraceValueInspectionService inspectionService)
    {
        if (expressionCompiler == null)
        {
            throw new ArgumentNullException(nameof(expressionCompiler));
        }

        if (inspectionService == null)
        {
            throw new ArgumentNullException(nameof(inspectionService));
        }

        return _watchExpressionRegistry.PrepareSnapshot(
            entries,
            entry => expressionCompiler.Compile(
                entry.StatementId,
                entry.Expression,
                GetScopeVariables(entry.StatementId),
                entry.Steps));
    }

    public void CommitWatchExpressionSnapshot(PreparedWatchExpressionSnapshot prepared)
        => _watchExpressionRegistry.CommitSnapshot(prepared);

    /// <summary>Takes a snapshot of the Execution Activity and clears the buffer. null if there are no statements to measure.</summary>
    public int[]? CollectExecutionActivitySnapshot()
    {
        if (_executionActivityBuffer.WordCount == 0)
        {
            return null;
        }

        var snapshot = new int[_executionActivityBuffer.WordCount];
        _executionActivityBuffer.CopyAndClearTo(snapshot);
        return snapshot;
    }

    /// <summary>When the Tracepoint is enabled, performs a depth 0 Trace Value capture and updates the Latest Trace Value Snapshot. Returns null when disabled.</summary>
    /// <remarks>
    /// At a statement with Watch Expressions, evaluates each against live values and appends "a node named by the expression string". An expression with the default extent gets only a summary (members are not read);
    /// one with an explicit extent copies members and elements accordingly. An unevaluable result becomes a node with a reason, and the stream continues.
    /// At a statement that does not record Locals, no summary is made per variable, and every expression is evaluated on its own (it cannot point to a Locals node). The value array is kept in the snapshot either way (expressions and Inspect use it).
    /// The snapshot entry bundles the activation epoch read when checking enabled and the Capture Context at capture.
    /// The epoch is not rechecked around publish (rare configuration races are handled safely by the epoch check in Inspect and by housekeeping).
    /// </remarks>
    public TraceHitRecord? CaptureTraceValues(
        int statementId,
        object?[] variables,
        CaptureContextToken captureContext,
        TraceValueInspectionService inspectionService)
    {
        if (variables == null)
        {
            throw new ArgumentNullException(nameof(variables));
        }

        if (!_tracepointRegistry.TryGetEnabled(statementId, out var activationEpoch, out var recordsLocals))
        {
            return null;
        }

        // For the hit time, only the monotonic clock is taken here (conversion to wall clock happens at flush; taken at the start so that the time spent on the capture is not mixed into the hit time).
        var monotonicTimestamp = Stopwatch.GetTimestamp();

        PublishLatestSnapshotSafely(statementId, variables, captureContext, activationEpoch);

        var locals = GetLocals(statementId);
        var watchExpressions = _watchExpressionRegistry.GetWatchExpressions(statementId);
        var evaluators = watchExpressions?.Evaluators;
        if (locals.Count != variables.Length)
        {
            // An inconsistency between the rewriter and the Map. Keep a hit truncated to the shorter one, and count it as an internal inconsistency.
            RecordInternalLoss();
        }

        var count = recordsLocals ? Math.Min(locals.Count, variables.Length) : 0;

        var evaluatorCount = evaluators?.Length ?? 0;
        var capturedVariables = count + evaluatorCount == 0 ? EmptyTraceValues : new TraceValueNode[count + evaluatorCount];

        for (var i = 0; i < count; i++)
        {
            capturedVariables[i] = TraceValueNode.From(locals[i].Name, variables[i]);
        }

        // An expression that is a Locals variable itself is not evaluated again; it points to the recorded value (the user's ToString is not called twice).
        // If Locals are not recorded, or a number exceeds the recorded count (an inconsistency between the rewriter and the Map), every expression is evaluated without pointing.
        var localIndexes = recordsLocals && count == locals.Count ? watchExpressions?.LocalIndexes : null;
        var extents = watchExpressions?.Extents;
        for (var i = 0; i < evaluatorCount; i++)
        {
            var evaluator = evaluators![i];
            if (localIndexes != null && localIndexes[i] != CompiledTraceValueExpression.NotALocal)
            {
                capturedVariables[count + i] = capturedVariables[localIndexes[i]];
            }
            else if (extents != null && !extents[i].IsSummaryOnly)
            {
                capturedVariables[count + i] = CopyWatchedValue(evaluator, extents[i], variables, inspectionService);
            }
            else
            {
                capturedVariables[count + i] = TraceValueNode.FromEvaluation(evaluator.Expression, evaluator.Evaluate(variables));
            }
        }

        // Time taken to record the values (material for the usage). Read the clock only once more, at the end of the recording (not added to any shared state; the sending side does the adding).
        var captureTicks = Stopwatch.GetTimestamp() - monotonicTimestamp;
        return new TraceHitRecord(BuildId, statementId, Environment.CurrentManagedThreadId, monotonicTimestamp, capturedVariables, count, localIndexes, captureTicks, localsNotRecorded: !recordsLocals);
    }

    /// <summary>Copies the value of an expression according to its extent. Even if the copying throws, the hit is kept, and the reason is written on the node of that expression.</summary>
    private static TraceValueNode CopyWatchedValue(
        CompiledTraceValueExpression evaluator, TraceValueExtent extent, object?[] variables, TraceValueInspectionService inspectionService)
    {
        var evaluation = evaluator.Evaluate(variables);
        try
        {
            return inspectionService.BuildEvaluationNode(evaluator.Expression, evaluation, evaluator.ResultType, extent, out _);
        }
        catch (Exception ex)
        {
            // The copying turns exceptions from members and enumeration into nodes. Only the others get here
            return TraceValueNode.FromEvaluation(
                evaluator.Expression,
                TraceValueEvaluation.Unevaluable(TraceValueEvaluationStatus.EvaluationThrew, "The value could not be copied: " + ex.GetType().Name + ": " + ex.Message));
        }
    }

    /// <summary>The Execution Node that a trace event (hit, wait) of the statement points to. For a statement inside a loop, the current iteration node (created if there is none). Otherwise <paramref name="current"/> as is.</summary>
    public ExecutionNode? ResolveHitNode(int statementId, ExecutionNode? current) => _loops.ResolveHitNode(statementId, current, this);

    /// <summary>Parent for the node of a method called from inside <paramref name="current"/> (a method node of this project).</summary>
    public ExecutionNode ResolveChildParent(ExecutionNode current, bool ofIterator) => _loops.ResolveChildParent(current, ofIterator);

    /// <summary>Fixes the query target of an InspectRequest (declared variables and the snapshot entry) at the time of acceptance and returns it. This call is the linearization point of the Inspect query.</summary>
    /// <remarks>
    /// The entry is read atomically only once and is not swapped by later TraceHits or Tracepoint removal.
    /// If the Tracepoint is disabled, or the activation epoch of the entry differs from the current one, it is fixed as
    /// having no entry (with a CacheMiss reason), so that references of an old generation are not evaluated.
    /// </remarks>
    public TraceValueInspectionInput CreateInspectionInput(int statementId)
    {
        var scopeVariables = GetScopeVariables(statementId);

        if (!_latestTraceValueSnapshotCache.TryGetEntry(statementId, out var entry))
        {
            if (_latestTraceValueSnapshotCache.TryGetPublishFailure(statementId, out var exceptionTypeName))
            {
                return TraceValueInspectionInput.InternalError(
                    statementId, scopeVariables,
                    $"RTD internal error: the latest Locals for statement {statementId} could not be kept ({exceptionTypeName}).");
            }

            return new TraceValueInspectionInput(
                statementId, scopeVariables, null, $"No cached Locals for statement {statementId}.");
        }

        if (!_tracepointRegistry.TryGetEnabledEpoch(statementId, out var currentEpoch)
            || currentEpoch != entry.TracepointActivationEpoch)
        {
            return new TraceValueInspectionInput(
                statementId, scopeVariables, null,
                $"Tracepoint for statement {statementId} is disabled or the cached Locals are stale.");
        }

        return new TraceValueInspectionInput(statementId, scopeVariables, entry, string.Empty);
    }

    /// <summary>Variables of the statement and their static types, used for expression compilation.</summary>
    private IReadOnlyList<ExpressionScopeVariable> GetScopeVariables(int statementId)
    {
        var locals = GetLocals(statementId);
        var scopeVariables = new ExpressionScopeVariable[locals.Count];
        for (var i = 0; i < scopeVariables.Length; i++)
        {
            scopeVariables[i] = _staticTypes.Bind(locals[i]);
        }

        return scopeVariables;
    }

    private IReadOnlyList<LocalMapping> GetLocals(int statementId)
    {
        if (statementId < 0 || statementId >= ProjectInstrumentationMap.StatementMappings.Count)
        {
            return Array.Empty<LocalMapping>();
        }

        return ProjectInstrumentationMap.StatementMappings[statementId].Locals;
    }

    private void PublishLatestSnapshotSafely(int statementId, object?[] variables, CaptureContextToken captureContext, int activationEpoch)
    {
        try
        {
            _latestTraceValueSnapshotCache.Publish(
                statementId,
                new LatestTraceValueSnapshot(variables, captureContext, activationEpoch));
        }
        catch (Exception ex)
        {
            // A failure to update the snapshot must not break the TraceHit capture on the execution hot path.
            // Leaving the old entry would make Inspect evaluate an old value as the latest, so remove it and set a mark that lets Inspect answer with an internal error.
            _latestTraceValueSnapshotCache.ReportPublishFailed(statementId, ex.GetType().Name);
        }
    }

    private static readonly TraceValueNode[] EmptyTraceValues = Array.Empty<TraceValueNode>();

    private static readonly int[] NoBits = Array.Empty<int>();
}
