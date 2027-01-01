using RealtimeDebugger.Observation.Domain.Models.Trace;
using RealtimeDebugger.Observation.Public.TraceValueExpressions;

namespace RealtimeDebugger.Observation.Public.Inspect;

/// <summary>One-time expansion result for an InspectRequest. Returns the named target (run id + BuildId + statementId + expression).</summary>
/// <remarks>The same type is returned when the host side could not resolve the target, and Status (RunNotFound / ProjectNotFound) gives the reason.</remarks>
/// <param name="RequestId">Identifier given to each request (for matching the response).</param>
/// <param name="RunId">Named run.</param>
/// <param name="BuildId">Build the name resolved to. null if it could not be resolved.</param>
/// <param name="ProjectStableKey">Key of that build. null for a project without a key, or if it could not be resolved.</param>
/// <param name="StatementId">Statement that was the context of the evaluation.</param>
/// <param name="Expression">Evaluated expression.</param>
/// <param name="Status">Kind of result. Even with <see cref="InspectResponseStatus.Success"/>, <paramref name="Result"/> is null if the expression was rejected.</param>
/// <param name="CompilationResult">Result of the debuggee compiling the expression. Has a value only on Success; if other than Accepted, the expression was rejected.</param>
/// <param name="ErrorSummary">Reason for the failure (an English sentence). Empty on Success and on a failure to resolve the target.</param>
/// <param name="Result">Tree of the evaluated value (with children according to <paramref name="Extent"/>). Has a value only when the expression was accepted and evaluated.</param>
/// <param name="Extent">Trace Value Extent actually used (numbers omitted in the request are filled in. Elements is the number it tried to copy; 0 for a non-sequence or a sequence not enumerated). Has a value only when evaluated.</param>
/// <param name="ElapsedMicros">Time the debuggee spent evaluating the expression and copying the value (microseconds, excluding compile and round trip). A guide to the hit cost of the expression as a Watch Expression. Has a value only when evaluated.</param>
[Governance.ExternalShape]
public sealed record InspectResponse(
    string RequestId,
    Guid RunId,
    Guid? BuildId,
    string? ProjectStableKey,
    int StatementId,
    string Expression,
    InspectResponseStatus Status,
    TraceValueExpressionCompilationResult? CompilationResult,
    string ErrorSummary,
    VariableNode? Result,
    TraceValueExtent? Extent = null,
    long? ElapsedMicros = null);
