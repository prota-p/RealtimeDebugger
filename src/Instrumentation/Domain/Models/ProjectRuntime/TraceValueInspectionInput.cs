using RealtimeDebugger.Governance;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;
using RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;
using RealtimeDebugger.Instrumentation.Domain.Services;
using System;
using System.Collections.Generic;
using DomainCompilationResult = RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions.TraceValueExpressionCompilationResult;

namespace RealtimeDebugger.Instrumentation.Domain.Models.ProjectRuntime;

/// <summary>Query target fixed when an InspectRequest is accepted. Bundles the declared variables and the snapshot entry; the time it is fixed is the linearization point of the Inspect query.</summary>
/// <remarks>
/// The entry is fixed by a single atomic read at acceptance and is not swapped by later TraceHits or Tracepoint removal.
/// A null entry means no capture has occurred, it was cleared, or the generation does not match, and evaluation results in CacheMiss.
/// </remarks>
[DomainRole(DomainRole.ValueObject)]
internal sealed class TraceValueInspectionInput
{
    public TraceValueInspectionInput(
        int statementId,
        IReadOnlyList<ExpressionScopeVariable> scopeVariables,
        LatestTraceValueSnapshot? entry,
        string cacheMissReason)
    {
        StatementId = statementId;
        ScopeVariables = scopeVariables ?? throw new ArgumentNullException(nameof(scopeVariables));
        Entry = entry;
        CacheMissReason = cacheMissReason ?? string.Empty;
    }

    private TraceValueInspectionInput(int statementId, IReadOnlyList<ExpressionScopeVariable> scopeVariables, string internalErrorReason)
        : this(statementId, scopeVariables, null, string.Empty)
    {
        InternalErrorReason = internalErrorReason;
    }

    /// <summary>The entry could not be kept because of a failure of RTD itself (not "there is none yet"). Evaluation results in Error, not CacheMiss.</summary>
    public static TraceValueInspectionInput InternalError(int statementId, IReadOnlyList<ExpressionScopeVariable> scopeVariables, string reason)
        => new TraceValueInspectionInput(statementId, scopeVariables, reason ?? string.Empty);

    /// <summary>If not empty, the reason there is no entry is an internal error of RTD.</summary>
    public string InternalErrorReason { get; } = string.Empty;

    public int StatementId { get; }

    /// <summary>Variables of the statement and their static types, used for expression compilation.</summary>
    public IReadOnlyList<ExpressionScopeVariable> ScopeVariables { get; }

    /// <summary>The fixed snapshot entry. If null, it cannot be evaluated (<see cref="CacheMissReason"/> is the reason).</summary>
    public LatestTraceValueSnapshot? Entry { get; }

    public bool HasEntry => Entry != null;

    public string CacheMissReason { get; }

    /// <summary>Applies the compilation result to the fixed entry and creates the Inspect result. If the expression was rejected, returns the compilation rejection before considering whether there is a snapshot.</summary>
    /// <remarks>Evaluation when there is an entry (Evaluate, depth 1 expansion, summary formatting) can call user code, so the caller sets up the execution context and Observation Suppression before calling.</remarks>
    public TraceValueInspectionResult Evaluate(
        DomainCompilationResult compilationResult,
        string expression,
        TraceValueInspectionService inspectionService,
        TraceValueExtent extent)
    {
        if (compilationResult == null)
        {
            throw new ArgumentNullException(nameof(compilationResult));
        }

        if (inspectionService == null)
        {
            throw new ArgumentNullException(nameof(inspectionService));
        }

        if (!compilationResult.IsAccepted)
        {
            return TraceValueInspectionResult.Success(compilationResult, null);
        }

        if (Entry == null)
        {
            return InternalErrorReason.Length > 0
                ? TraceValueInspectionResult.Error(InternalErrorReason)
                : TraceValueInspectionResult.CacheMiss(CacheMissReason);
        }

        var compiled = compilationResult.Compiled!;
        var targetNode = inspectionService.BuildEvaluationNode(expression, compiled.Evaluate(Entry.Values), compiled.ResultType, extent, out var used);
        return TraceValueInspectionResult.Success(compilationResult, targetNode, used);
    }
}
