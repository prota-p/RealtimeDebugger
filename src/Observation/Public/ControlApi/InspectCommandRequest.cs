namespace RealtimeDebugger.Observation.Public.ControlApi;

/// <summary>Request of `POST /api/inspect`. The target is named by run id + project + statementId.</summary>
/// <param name="RunId">Run to evaluate in (value from `GET /api/runs`).</param>
/// <param name="Project">BuildId of a build of the run, or ProjectStableKey (its name). If the Key matches 2 or more builds, 409 returns the candidates.</param>
/// <param name="StatementId">Statement that is the context of the evaluation. The variables at the time that statement is hit can be used.</param>
/// <param name="Expression">Expression to evaluate (same grammar as Watch Expression).</param>
/// <param name="Extent">How much of the value to copy. If omitted, the Inspect default (1 level of members. Up to 100 elements for a sequence with a count). A number out of range is 400.</param>
/// <param name="Steps">Step limit: how many steps the evaluation may advance through sequences passed to <c>Enumerable</c> (1 to 1000000). 10000 if omitted. Out of range is 400.</param>
/// <remarks>The response serializes <see cref="Inspect.InspectResponse"/> as is (no duplicate type is made).</remarks>
[Governance.ExternalShape]
public sealed record InspectCommandRequest(
    Guid RunId,
    string Project,
    int StatementId,
    string Expression,
    Inspect.TraceValueExtent? Extent = null,
    int? Steps = null)
{
    /// <summary>Upper limit of <see cref="Steps"/>.</summary>
    public const int MaxSteps = 1_000_000;

    /// <summary>Whether steps is within range (an omitted value is within range).</summary>
    public static bool IsValidSteps(int? steps) => steps is null or (>= 1 and <= MaxSteps);
}
