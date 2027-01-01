namespace RealtimeDebugger.Observation.Public.Inspect;

/// <summary>Status of an InspectResponse. The classification of the evaluation stage returned by the debuggee (same values as Protocol), plus failures of the host side to resolve the target.</summary>
/// <remarks>The reason is returned as a code, and the reader (UI / AI) makes the wording. Mapping to HTTP: RunNotFound / ProjectNotFound = 404, anything else = the body of a 200.</remarks>
[Governance.ExternalShape]
public enum InspectResponseStatus
{
    /// <summary>A value of no kind (version mismatch).</summary>
    Unspecified = 0,

    /// <summary>It got as far as evaluation. CompilationResult of the response tells whether the expression was rejected, and Result is the value.</summary>
    Success = 1,

    /// <summary>The debuggee does not have the project of that build (its registration was removed or switched).</summary>
    ProjectRuntimeNotFound = 2,

    /// <summary>There is no material for evaluation at that statement (the values captured by the latest hit). Not hit yet, no Tracepoint, or it was removed.</summary>
    CacheMiss = 3,

    /// <summary>Could not be evaluated due to an internal error of RTD (such as values not being kept at the latest hit). The reason is ErrorSummary of the response.</summary>
    Error = 4,

    /// <summary>The Capture Context could not start the evaluation callback within the time limit (not an abort of an evaluation already started). Can be retried.</summary>
    EvaluationTimedOut = 5,

    /// <summary>The Inspect execution slots in the debuggee were full. It is not put in a wait queue, so it can be retried.</summary>
    EvaluationBusy = 6,

    /// <summary>The named run is not registered (not connected, or ended). Determined on the host side and not sent to the debuggee.</summary>
    RunNotFound = 7,

    /// <summary>The named run does not have the project of that build. Determined on the host side and not sent to the debuggee.</summary>
    ProjectNotFound = 8,

    /// <summary>The named run existed, but the debuggee disconnected before the request was sent or before the response arrived. Determined on the host side.</summary>
    Disconnected = 9
}
