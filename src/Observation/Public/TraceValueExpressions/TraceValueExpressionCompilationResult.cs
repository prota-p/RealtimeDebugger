namespace RealtimeDebugger.Observation.Public.TraceValueExpressions;

/// <summary>Compile result status of a Trace Value Expression.</summary>
[Governance.ExternalShape]
public enum TraceValueExpressionCompilationStatus
{
    /// <summary>A value of no kind (version mismatch).</summary>
    Unspecified = 0,

    /// <summary>Accepted. The value appears in hits.</summary>
    Accepted = 1,

    /// <summary>The expression string could not be read (a grammar error).</summary>
    ParseError = 2,

    /// <summary>The variable at the head of the expression is not among the variables that can be recorded at that statement.</summary>
    UnknownVariable = 4,

    /// <summary>The static type of a variable, or a type name written in the expression (new / cast), cannot be resolved to a type.</summary>
    TypeUnresolved = 5,

    /// <summary>Any other compile failure.</summary>
    Error = 6
}

/// <summary>Common compile result for one expression.</summary>
/// <param name="StatementId">Statement at which the expression is evaluated.</param>
/// <param name="Expression">Compiled expression.</param>
/// <param name="Status">Whether it was accepted, or the kind of rejection.</param>
/// <param name="ErrorSummary">Reason for the rejection (an English sentence). Empty when accepted.</param>
[Governance.ExternalShape]
public sealed record TraceValueExpressionCompilationResult(
    int StatementId,
    string Expression,
    TraceValueExpressionCompilationStatus Status,
    string ErrorSummary);
