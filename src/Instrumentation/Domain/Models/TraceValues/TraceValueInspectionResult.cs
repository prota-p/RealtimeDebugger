using System;
using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValues;

/// <summary>Result status of processing an Inspect request. The evaluation status of the expression itself is expressed by EvaluationStatus of the target node.</summary>
[DomainRole(DomainRole.ValueObject)]
internal enum TraceValueInspectionStatus
{
    Unspecified = 0,
    Success = 1,
    // A missing project (ProjectRuntimeNotFound) is not placed in this enum, because
    // Application (InspectEvaluationService) responds with a Protocol status before Domain is reached.
    // EvaluationBusy / EvaluationTimedOut are likewise statuses decided by Application and are not placed here
    // (see the status convention in layer-policies.md「アプリケーション層の構成ポリシー」)
    CacheMiss = 2,
    Error = 3
}

/// <summary>Result of evaluation and expansion on the debuggee side for an InspectRequest (output contract of Inspect).</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceValueInspectionResult
{
    private TraceValueInspectionResult(
        TraceValueInspectionStatus status,
        string errorSummary,
        TraceValueExpressions.TraceValueExpressionCompilationResult? compilationResult,
        TraceValueNode? result,
        TraceValueExtent? usedExtent = null)
    {
        Status = status;
        ErrorSummary = errorSummary;
        CompilationResult = compilationResult;
        Result = result;
        UsedExtent = usedExtent;
    }

    /// <summary>The extent actually used (with the numbers that were not written filled in). Present only when evaluated.</summary>
    public TraceValueExtent? UsedExtent { get; }

    public TraceValueInspectionStatus Status { get; }

    public string ErrorSummary { get; }

    public TraceValueExpressions.TraceValueExpressionCompilationResult? CompilationResult { get; }

    public TraceValueNode? Result { get; }

    /// <summary>
    /// Result when the processing path of the request succeeded. If the expression was rejected, pass null as <paramref name="result"/>
    /// (<paramref name="compilationResult"/>.Status is then something other than Accepted). If the expression was accepted and evaluated,
    /// pass a <paramref name="result"/> that holds the evaluation result (including a null value and unevaluable).
    /// </summary>
    public static TraceValueInspectionResult Success(
        TraceValueExpressions.TraceValueExpressionCompilationResult compilationResult,
        TraceValueNode? result,
        TraceValueExtent? usedExtent = null)
    {
        if (compilationResult == null)
        {
            throw new ArgumentNullException(nameof(compilationResult));
        }

        return new TraceValueInspectionResult(TraceValueInspectionStatus.Success, string.Empty, compilationResult, result, usedExtent);
    }

    public static TraceValueInspectionResult CacheMiss(string errorSummary)
        => new TraceValueInspectionResult(TraceValueInspectionStatus.CacheMiss, errorSummary, null, null);

    public static TraceValueInspectionResult Error(string errorSummary)
        => new TraceValueInspectionResult(TraceValueInspectionStatus.Error, errorSummary, null, null);
}
