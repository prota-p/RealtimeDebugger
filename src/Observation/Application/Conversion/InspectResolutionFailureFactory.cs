using RealtimeDebugger.Observation.Public.Inspect;

namespace RealtimeDebugger.Observation.Application.Conversion;

/// <summary>Builds Inspect failure responses that are settled by the host's own judgment (responses returned without sending to the debuggee).</summary>
/// <remarks>
/// The reason is expressed only by the Status code, and ErrorSummary is left empty (the backend does not write prose; the reader makes the wording from the status).
/// RequestId is empty: no request was issued.
/// </remarks>
internal static class InspectResolutionFailureFactory
{
    /// <summary>The named run is not registered (not connected, or already ended).</summary>
    public static InspectResponse RunNotFound(Guid runId, Guid? buildId, int statementId, string expression)
        => Create(runId, buildId, statementId, expression, InspectResponseStatus.RunNotFound);

    /// <summary>The named run existed, but it disconnected before the request was sent or before the response arrived (must not say "there is no run").</summary>
    public static InspectResponse Disconnected(Guid runId, Guid? buildId, int statementId, string expression)
        => Create(runId, buildId, statementId, expression, InspectResponseStatus.Disconnected);

    /// <summary>The named run has no project of that build.</summary>
    public static InspectResponse ProjectNotFound(Guid runId, Guid? buildId, int statementId, string expression)
        => Create(runId, buildId, statementId, expression, InspectResponseStatus.ProjectNotFound);

    private static InspectResponse Create(Guid runId, Guid? buildId, int statementId, string expression, InspectResponseStatus status)
        => new(
            RequestId: string.Empty,
            runId,
            buildId,
            ProjectStableKey: null,
            statementId,
            expression,
            status,
            CompilationResult: null,
            ErrorSummary: string.Empty,
            Result: null);
}
