using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Instrumentation.Domain.Models.TraceValueExpressions;

/// <summary>Status of the result of one evaluation of a Trace Value Expression. Anything other than Ok means "unevaluable" (with a reason).</summary>
/// <remarks>"The value is null" is Ok (null as a value), not unevaluable. It is a byte to fit TraceValueNode in 48 bytes (the same as <see cref="TraceValues.TraceValueKind"/>).</remarks>
[DomainRole(DomainRole.ValueObject)]
internal enum TraceValueEvaluationStatus : byte
{
    Ok = 0,
    IntermediateNull = 1,
    KeyNotFound = 2,
    IndexOutOfRange = 3,
    EvaluationThrew = 4,
    StepLimitReached = 5
}

/// <summary>Result of one evaluation of a Trace Value Expression. Holds the value (when Ok), or the reason and details of why it is unevaluable.</summary>
[DomainRole(DomainRole.ValueObject)]
internal readonly struct TraceValueEvaluation
{
    private TraceValueEvaluation(TraceValueEvaluationStatus status, object? value, string detail)
    {
        Status = status;
        Value = value;
        Detail = detail;
    }

    public TraceValueEvaluationStatus Status { get; }

    /// <summary>Value of the evaluation result. Valid only when Ok (including the case of null).</summary>
    public object? Value { get; }

    /// <summary>Details for display when unevaluable (such as the exception type name). Empty when Ok.</summary>
    public string Detail { get; }

    public static TraceValueEvaluation Ok(object? value)
        => new TraceValueEvaluation(TraceValueEvaluationStatus.Ok, value, string.Empty);

    public static TraceValueEvaluation Unevaluable(TraceValueEvaluationStatus status, string detail)
        => new TraceValueEvaluation(status, null, detail);
}
