using RealtimeDebugger.Governance;

namespace RealtimeDebugger.Observation.Domain.Models.Trace;

/// <summary>Evaluation status of an expression (Watch Expression or Inspect). Anything other than Ok means "cannot be evaluated" (with a reason). "The value is null" is Ok + <see cref="VariableKind"/>.Null and does not mean it cannot be evaluated.</summary>
[DomainRole(DomainRole.ValueObject)]
[Governance.ExternalShape]
public enum EvaluationStatus
{
    /// <summary>A value without a kind (version mismatch).</summary>
    Unspecified = 0,

    /// <summary>Evaluated (Ok even if the value is null, in which case the kind is Null).</summary>
    Ok = 1,

    /// <summary>A value in the middle of the expression was null, so the rest could not be followed.</summary>
    IntermediateNull = 2,

    /// <summary>The dictionary did not have the key.</summary>
    KeyNotFound = 3,

    /// <summary>The index was out of range.</summary>
    IndexOutOfRange = 4,

    /// <summary>An exception was thrown during evaluation (such as by a getter).</summary>
    EvaluationThrew = 5,

    /// <summary>The evaluation exceeded the Step Limit (<c>steps</c>). A count from partway through is not given as an answer.</summary>
    StepLimitReached = 6
}
