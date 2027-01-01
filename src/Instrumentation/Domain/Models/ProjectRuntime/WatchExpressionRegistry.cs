using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using System;
using System.Collections.Generic;
using System.Threading;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Implementation part of ProjectRuntimeState. Holds the compiled Trace Value Expression evaluators of each statement.</summary>
/// <remarks>
/// The writer is control message processing (single-writer), which finishes compilation when applying a snapshot.
/// The reader (the TraceHit capture when a Tracepoint is enabled) only runs the compiled evaluators.
/// Watches are a sparse configuration limited to a small number of statements, so the dictionary snapshot keyed by StatementId is rebuilt as a whole and
/// its reference is swapped, which never shows the reader an intermediate state in the middle of an apply. The dictionary is treated as immutable after the swap.
/// So as not to recompile unchanged entries under the resend-everything specification (all entries are resent even for a partial change),
/// it holds a compiled cache keyed by (StatementId, Expression, Steps) and discards keys not included in the new snapshot.
/// </remarks>
[DomainRole(DomainRole.AggregatePart)]
internal sealed class WatchExpressionRegistry
{
    private static readonly Dictionary<int, StatementWatchExpressions> EmptySnapshot =
        new Dictionary<int, StatementWatchExpressions>();

    private readonly int _statementCount;

    private Dictionary<int, StatementWatchExpressions> _evaluatorsByStatement;
    // The step limit is baked into the expression, so it is part of the key
    private Dictionary<(int StatementId, string Expression, int Steps), CompiledTraceValueExpression> _compiledCache;

    public WatchExpressionRegistry(int statementCount)
    {
        if (statementCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(statementCount), "Statement count must be non-negative.");
        }

        _statementCount = statementCount;
        _evaluatorsByStatement = EmptySnapshot;
        _compiledCache = new Dictionary<(int, string, int), CompiledTraceValueExpression>();
    }

    /// <summary>Applies a Watch Expression snapshot by replacement and returns the accept/reject result for each entry. An empty snapshot means clearing everything.</summary>
    /// <param name="entries">The requested entries.</param>
    /// <param name="compile">Delegate that compiles on a cache miss.</param>
    public IReadOnlyList<TraceValueExpressionCompilationResult> ApplySnapshot(
        IReadOnlyList<WatchExpressionRequest> entries,
        Func<WatchExpressionRequest, TraceValueExpressionCompilationResult> compile)
    {
        var prepared = PrepareSnapshot(entries, compile);
        CommitSnapshot(prepared);
        return prepared.Results;
    }

    /// <summary>Takes a Watch Expression snapshot as far as compilation and returns it (not yet visible to readers). <see cref="CommitSnapshot"/> swaps it in.</summary>
    /// <remarks>Separates the time-consuming compilation from the swap, so that one configuration message can be switched almost all at once. Never insert another preparation between a preparation and its swap (single-writer).</remarks>
    public PreparedWatchExpressionSnapshot PrepareSnapshot(
        IReadOnlyList<WatchExpressionRequest> entries,
        Func<WatchExpressionRequest, TraceValueExpressionCompilationResult> compile)
    {
        if (entries == null)
        {
            throw new ArgumentNullException(nameof(entries));
        }

        if (compile == null)
        {
            throw new ArgumentNullException(nameof(compile));
        }

        var results = new List<TraceValueExpressionCompilationResult>(entries.Count);
        var newCache = new Dictionary<(int, string, int), CompiledTraceValueExpression>(entries.Count);
        var evaluatorsByStatement = new Dictionary<int, List<(CompiledTraceValueExpression Compiled, TraceValueExtent Extent)>>();

        foreach (var entry in entries)
        {
            if (entry.StatementId < 0 || entry.StatementId >= _statementCount)
            {
                results.Add(TraceValueExpressionCompilationResult.Rejected(
                    entry.StatementId,
                    entry.Expression,
                    TraceValueExpressionCompilationStatus.Error,
                    $"StatementId {entry.StatementId} is outside the project instrumentation map (StatementCount={_statementCount})."));
                continue;
            }

            var key = (entry.StatementId, entry.Expression, entry.Steps);
            if (newCache.TryGetValue(key, out var duplicate))
            {
                // Merge duplicates of the same entry into one evaluator. Feedback is returned for each entry.
                results.Add(TraceValueExpressionCompilationResult.Accepted(duplicate));
                continue;
            }

            if (_compiledCache.TryGetValue(key, out var cached))
            {
                newCache[key] = cached;
                AddEvaluator(evaluatorsByStatement, cached, entry.Extent);
                results.Add(TraceValueExpressionCompilationResult.Accepted(cached));
                continue;
            }

            var result = compile(entry);
            results.Add(result);

            if (result.IsAccepted && result.Compiled != null)
            {
                newCache[key] = result.Compiled;
                AddEvaluator(evaluatorsByStatement, result.Compiled, entry.Extent);
            }
        }

        var snapshot = EmptySnapshot;
        if (evaluatorsByStatement.Count > 0)
        {
            snapshot = new Dictionary<int, StatementWatchExpressions>(evaluatorsByStatement.Count);
            foreach (var pair in evaluatorsByStatement)
            {
                var evaluators = new CompiledTraceValueExpression[pair.Value.Count];
                var extents = new TraceValueExtent[pair.Value.Count];
                for (var i = 0; i < evaluators.Length; i++)
                {
                    (evaluators[i], extents[i]) = pair.Value[i];
                }

                snapshot.Add(pair.Key, new StatementWatchExpressions(evaluators, extents));
            }
        }

        return new PreparedWatchExpressionSnapshot(results, snapshot, newCache);
    }

    public void CommitSnapshot(PreparedWatchExpressionSnapshot prepared)
    {
        if (prepared == null)
        {
            throw new ArgumentNullException(nameof(prepared));
        }

        Volatile.Write(ref _evaluatorsByStatement, prepared.EvaluatorsByStatement);
        _compiledCache = prepared.CompiledCache;
    }

    /// <summary>Returns the compiled expressions of a statement if it has any. null if none.</summary>
    public StatementWatchExpressions? GetWatchExpressions(int statementId)
    {
        var snapshot = Volatile.Read(ref _evaluatorsByStatement);
        return snapshot.TryGetValue(statementId, out var evaluators) ? evaluators : null;
    }

    private static void AddEvaluator(
        Dictionary<int, List<(CompiledTraceValueExpression Compiled, TraceValueExtent Extent)>> evaluatorsByStatement,
        CompiledTraceValueExpression compiled,
        TraceValueExtent extent)
    {
        if (!evaluatorsByStatement.TryGetValue(compiled.StatementId, out var evaluators))
        {
            evaluators = new List<(CompiledTraceValueExpression, TraceValueExtent)>();
            evaluatorsByStatement.Add(compiled.StatementId, evaluators);
        }

        evaluators.Add((compiled, extent));
    }
}

/// <summary>Watch Expression snapshot that has been compiled but not yet swapped in.</summary>
[DomainRole(DomainRole.ValueObject)]
internal sealed class PreparedWatchExpressionSnapshot
{
    internal PreparedWatchExpressionSnapshot(
        IReadOnlyList<TraceValueExpressionCompilationResult> results,
        Dictionary<int, StatementWatchExpressions> evaluatorsByStatement,
        Dictionary<(int StatementId, string Expression, int Steps), CompiledTraceValueExpression> compiledCache)
    {
        Results = results;
        EvaluatorsByStatement = evaluatorsByStatement;
        CompiledCache = compiledCache;
    }

    /// <summary>Accept/reject result for each entry.</summary>
    public IReadOnlyList<TraceValueExpressionCompilationResult> Results { get; }

    internal Dictionary<int, StatementWatchExpressions> EvaluatorsByStatement { get; }

    internal Dictionary<(int StatementId, string Expression, int Steps), CompiledTraceValueExpression> CompiledCache { get; }
}
